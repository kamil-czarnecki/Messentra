using System.Collections.Concurrent;
using System.Transactions;
using Azure.Messaging.ServiceBus;
using Messentra.Infrastructure.AzureServiceBus.Factories;

namespace Messentra.Infrastructure.AzureServiceBus.DeadLetter;

public sealed class AzureServiceBusDlqReplayer(IAzureServiceBusClientFactory clientFactory, TimeProvider timeProvider)
    : IAzureServiceBusDlqReplayer
{
    // 100 copies + 100 completes in one transaction measured fine (~136 msg/s vs ~5 msg/s per-message)
    private const int ReceiveBatchSize = 100;
    private const int PeekPageSize = 250;
    private const int Parallelism = 64;
    private static readonly TimeSpan ReceiveWait = TimeSpan.FromSeconds(5);
    // Service Bus can return an empty batch while messages remain; only several in a row mean it stopped handing out
    private const int EmptyReceivesBeforeExhausted = 3;

    // Dead-letter metadata is stored as application properties; a replayed copy must not carry stale error data
    private static readonly HashSet<string> OmittedProperties =
        new(["DeadLetterReason", "DeadLetterErrorDescription", "DeadLetterSource"], StringComparer.OrdinalIgnoreCase);

    public async Task<DlqReplayResult> Replay(
        ConnectionInfo info,
        DlqReplaySource source,
        IReadOnlyCollection<long> targetSequenceNumbers,
        int maxMessagesToReceive,
        TimeSpan lockDuration,
        Func<DlqReplayResult, Task> onBatchCommitted,
        CancellationToken ct)
    {
        var run = new ReplayRun(targetSequenceNumbers);
        // Renew well before the lock expires; measured on the local clock only (no broker/local clock skew)
        var renewAfter = lockDuration / 2;

        // A cross-entity transaction client is bound to the first entity it touches, so each replay gets its own
        var client = await clientFactory.CreateTransactionalClient(info, ct);
        ServiceBusReceiver? receiver = null;
        try
        {
            receiver = CreateReceiver(client, source);
            var sender = client.CreateSender(TargetEntity(source));
            var emptyReceives = 0;

            while (run.Remaining.Count > 0 && run.Received < maxMessagesToReceive)
            {
                await RenewDueLocks(receiver, run, renewAfter, ct);

                var batch = await receiver.ReceiveMessagesAsync(
                    Math.Min(ReceiveBatchSize, maxMessagesToReceive - run.Received), ReceiveWait, ct);
                if (batch.Count == 0)
                {
                    if (++emptyReceives < EmptyReceivesBeforeExhausted)
                        continue;

                    break;
                }

                emptyReceives = 0;

                var targets = new List<ServiceBusReceivedMessage>();
                foreach (var message in batch)
                {
                    run.Received++;
                    var now = timeProvider.GetUtcNow();

                    // Came back after its lock expired: our old lock is gone, hold it again with the new one
                    run.ReleaseIfHeld(message.SequenceNumber);

                    if (!run.Remaining.Remove(message.SequenceNumber))
                    {
                        run.Hold(message, now);
                    }
                    else if (!string.IsNullOrEmpty(message.DeadLetterSource))
                    {
                        // Auto-forwarded from another entity: resending it here could deliver it somewhere it never belonged
                        run.Skipped.Add(message.SequenceNumber);
                        run.Hold(message, now);
                    }
                    else
                    {
                        // Held until its send batch commits, so it's abandoned if the run stops before that
                        targets.Add(message);
                        run.Hold(message, now);
                    }
                }

                if (targets.Count > 0)
                    await ReplayBatch(receiver, sender, targets, run, renewAfter, onBatchCommitted, ct);
            }

            // Whether the queue stopped handing out messages or the receive cap was reached, targets still in the
            // dead-letter queue are unreachable rather than gone
            var (notFound, unreachable) = await SplitMissingTargets(receiver, run.Remaining, ct);
            return run.Result(notFound, unreachable);
        }
        finally
        {
            if (receiver is not null)
            {
                await Parallel.ForEachAsync(
                    run.Held,
                    new ParallelOptions { MaxDegreeOfParallelism = Parallelism },
                    async (held, _) => await TryAbandon(receiver, held.Message));
            }

            await client.DisposeAsync();
        }
    }

    /// <summary>
    /// Moves the targets of one received batch in send batches that fit Service Bus's size limit; each send batch and
    /// the completes of its originals commit in one transaction, after which progress is reported.
    /// </summary>
    private async Task ReplayBatch(
        ServiceBusReceiver receiver,
        ServiceBusSender sender,
        IReadOnlyList<ServiceBusReceivedMessage> targets,
        ReplayRun run,
        TimeSpan renewAfter,
        Func<DlqReplayResult, Task> onBatchCommitted,
        CancellationToken ct)
    {
        var pending = new Queue<ServiceBusReceivedMessage>(targets);
        while (pending.Count > 0)
        {
            // One received batch can take many send batches (and progress saves): keep held locks alive in between
            await RenewDueLocks(receiver, run, renewAfter, ct);

            var chunk = new List<ServiceBusReceivedMessage>();
            try
            {
                using var batch = await sender.CreateMessageBatchAsync(ct);
                while (pending.Count > 0 && batch.TryAddMessage(CreateCopy(pending.Peek())))
                    chunk.Add(pending.Dequeue());

                if (chunk.Count == 0)
                {
                    // Doesn't fit even in an empty batch: it can't be sent at all
                    await Fail(receiver, run, [pending.Dequeue()], "The message is too large to send to Service Bus.");
                    continue;
                }

                // The copies and completes of this send batch commit together when the scope is disposed
                using (var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
                {
                    await sender.SendMessagesAsync(batch, ct);
                    await Task.WhenAll(chunk.Select(m => receiver.CompleteMessageAsync(m, ct)));
                    scope.Complete();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Rolled back as a whole: nothing of this send batch was sent or removed. If the batch couldn't even be
                // created, the remaining targets fail too.
                var failed = chunk.Count > 0 ? chunk : pending.ToList();
                if (chunk.Count == 0)
                    pending.Clear();
                await Fail(receiver, run, failed, ex.Message);
                continue;
            }

            foreach (var message in chunk)
                run.ReleaseIfHeld(message.SequenceNumber);
            run.Replayed.AddRange(chunk.Select(m => m.SequenceNumber));
            await onBatchCommitted(run.Result(notFound: 0, unreachable: 0));
        }
    }

    private static async Task Fail(
        ServiceBusReceiver receiver,
        ReplayRun run,
        IReadOnlyList<ServiceBusReceivedMessage> messages,
        string reason)
    {
        foreach (var message in messages)
        {
            run.ReleaseIfHeld(message.SequenceNumber);
            run.Failures.Add(new DlqReplayFailure(message.SequenceNumber, reason));
            await TryAbandon(receiver, message);
        }
    }

    /// <summary>
    /// After the dead-letter queue stopped handing out messages: targets still visible to peek (which ignores locks)
    /// are unreachable, the rest are gone.
    /// </summary>
    private static async Task<(int NotFound, int Unreachable)> SplitMissingTargets(
        ServiceBusReceiver receiver,
        HashSet<long> remaining,
        CancellationToken ct)
    {
        if (remaining.Count == 0)
            return (0, 0);

        var last = remaining.Max();
        long? from = remaining.Min();
        var stillThere = 0;
        while (from <= last)
        {
            var page = await receiver.PeekMessagesAsync(PeekPageSize, from, ct);
            if (page.Count == 0)
                break;

            stillThere += page.Count(m => remaining.Contains(m.SequenceNumber));
            from = page.Max(m => m.SequenceNumber) + 1;
        }

        return (remaining.Count - stillThere, stillThere);
    }

    private async Task RenewDueLocks(ServiceBusReceiver receiver, ReplayRun run, TimeSpan renewAfter, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        var due = run.Held.Where(h => now - h.LastLockedAt >= renewAfter).ToList();
        if (due.Count == 0)
            return;

        var lost = new ConcurrentBag<HeldMessage>();
        await Parallel.ForEachAsync(
            due,
            new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct },
            async (held, innerCt) =>
            {
                try
                {
                    await receiver.RenewMessageLockAsync(held.Message, innerCt);
                    held.LastLockedAt = timeProvider.GetUtcNow();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A lost lock on a held (non-replayed) message is harmless: it simply becomes available again
                    lost.Add(held);
                }
            });

        foreach (var held in lost)
            run.ReleaseIfHeld(held.Message.SequenceNumber);
    }

    private static ServiceBusReceiver CreateReceiver(ServiceBusClient client, DlqReplaySource source)
    {
        var options = new ServiceBusReceiverOptions
        {
            SubQueue = SubQueue.DeadLetter,
            ReceiveMode = ServiceBusReceiveMode.PeekLock,
            PrefetchCount = 0
        };

        return source switch
        {
            DlqReplaySource.Queue queue => client.CreateReceiver(queue.QueueName, options),
            DlqReplaySource.Subscription subscription => client.CreateReceiver(subscription.TopicName, subscription.SubscriptionName, options),
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };
    }

    private static string TargetEntity(DlqReplaySource source) =>
        source switch
        {
            DlqReplaySource.Queue queue => queue.QueueName,
            DlqReplaySource.Subscription subscription => subscription.TopicName,
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };

    private static ServiceBusMessage CreateCopy(ServiceBusReceivedMessage original)
    {
        // New MessageId: with duplicate detection on the target, the original id could make the copy be dropped
        // silently while the original is completed - the message would be lost
        var copy = new ServiceBusMessage(original.Body)
        {
            MessageId = Guid.NewGuid().ToString(),
            ContentType = original.ContentType,
            CorrelationId = original.CorrelationId,
            Subject = original.Subject,
            To = original.To,
            ReplyTo = original.ReplyTo,
            ReplyToSessionId = original.ReplyToSessionId
        };

        // With a session the SessionId is also the partition key (a different PartitionKey is rejected)
        if (!string.IsNullOrEmpty(original.SessionId))
            copy.SessionId = original.SessionId;
        else if (!string.IsNullOrEmpty(original.PartitionKey))
            copy.PartitionKey = original.PartitionKey;

        if (original.TimeToLive > TimeSpan.Zero)
            copy.TimeToLive = original.TimeToLive;

        foreach (var (key, value) in original.ApplicationProperties)
        {
            if (!OmittedProperties.Contains(key))
                copy.ApplicationProperties[key] = value;
        }

        return copy;
    }

    private static async Task TryAbandon(ServiceBusReceiver receiver, ServiceBusReceivedMessage message)
    {
        try
        {
            await receiver.AbandonMessageAsync(message, cancellationToken: CancellationToken.None);
        }
        catch
        {
            // The lock expires on its own; nothing else to do
        }
    }

    private sealed class HeldMessage(ServiceBusReceivedMessage message, DateTimeOffset lockedAt)
    {
        public ServiceBusReceivedMessage Message { get; } = message;
        public DateTimeOffset LastLockedAt { get; set; } = lockedAt;
    }

    private sealed class ReplayRun(IReadOnlyCollection<long> targets)
    {
        private readonly Dictionary<long, HeldMessage> _held = [];

        public HashSet<long> Remaining { get; } = targets.ToHashSet();
        public IEnumerable<HeldMessage> Held => _held.Values;
        public List<long> Replayed { get; } = [];
        public List<long> Skipped { get; } = [];
        public List<DlqReplayFailure> Failures { get; } = [];
        public int Received { get; set; }

        public void Hold(ServiceBusReceivedMessage message, DateTimeOffset lockedAt) =>
            _held[message.SequenceNumber] = new HeldMessage(message, lockedAt);

        public void ReleaseIfHeld(long sequenceNumber) => _held.Remove(sequenceNumber);

        public DlqReplayResult Result(int notFound, int unreachable) =>
            new(Replayed.Count, Failures.Count, notFound, Skipped.Count, [.. Failures], [.. Replayed], [.. Skipped], unreachable);
    }
}
