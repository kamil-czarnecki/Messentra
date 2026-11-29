using System.Collections.Concurrent;

namespace Messentra.Features.Explorer.Messages.ActionProgress;

/// <summary>
/// Runs a bulk message operation (complete, abandon, dead-letter) in parallel and reports progress per message.
/// </summary>
public static class ParallelMessageAction
{
    public static async Task RunAsync(
        IReadOnlyList<ServiceBusMessage> messages,
        ConcurrentBag<ServiceBusMessage> successful,
        IProgress<ActionProgressUpdate> progress,
        CancellationToken ct,
        Func<ServiceBusMessage, CancellationToken, Task> operation)
    {
        var succeeded = 0;
        var failed = 0;
        var total = messages.Count;
        // Counter change and report under one lock: every update is a consistent snapshot posted in order,
        // so the dialog (which drops updates whose total goes backwards) never discards one or its failure
        var progressLock = new Lock();

        void Report(bool isSuccess, string? failedId = null, string? failedReason = null)
        {
            lock (progressLock)
            {
                if (isSuccess)
                    succeeded++;
                else
                    failed++;

                progress.Report(new ActionProgressUpdate(
                    succeeded, failed, Math.Max(0, total - succeeded - failed), failedId, failedReason));
            }
        }

        await Parallel.ForEachAsync(
            messages,
            new ParallelOptions { MaxDegreeOfParallelism = 100, CancellationToken = ct },
            async (message, innerCt) =>
            {
                try
                {
                    await operation(message, innerCt);
                    successful.Add(message);
                    Report(isSuccess: true);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Report(
                        isSuccess: false,
                        failedId: message.Message.BrokerProperties.MessageId
                            ?? message.Message.BrokerProperties.SequenceNumber.ToString(),
                        failedReason: ex.Message);
                }
            });
    }
}
