using Messentra.Domain;
using Messentra.Features.Jobs.ReplayMessages;
using Messentra.Infrastructure.AzureServiceBus.DeadLetter;
using Messentra.Infrastructure.Database;

namespace Messentra.Features.Jobs.Stages.ReplayDeadLetteredMessages;

public interface IHasReplayRequest
{
    ReplayMessagesJobRequest GetReplayRequest();
    ReplayMessagesJobResponse? GetReplayProgress();
    void RecordReplayProgress(ReplayMessagesJobResponse progress);
}

/// <summary>
/// Replays the row's dead-lettered messages in transactional batches. Progress (which messages are done) is saved
/// after every committed batch, so a pause, a retry or an app restart continues with only the remaining messages.
/// </summary>
public sealed class ReplayDeadLetteredMessagesStage<TJob>(IAzureServiceBusDlqReplayer replayer, MessentraDbContext dbContext)
    : IStage<TJob, ReplayMessagesJobResponse>
    where TJob : Job, IHasReplayRequest, IStageCompletionHandler<ReplayMessagesJobResponse>
{
    private const string Stage = "Replaying messages";
    private static readonly TimeSpan FallbackLockDuration = TimeSpan.FromSeconds(30);

    public async Task Run(TJob job, CancellationToken ct)
    {
        var request = job.GetReplayRequest();
        var previous = job.GetReplayProgress();
        var handled = (previous?.HandledSequenceNumbers ?? []).ToHashSet();
        var targets = request.SequenceNumbers.Where(s => !handled.Contains(s)).ToList();
        var total = request.SequenceNumbers.Count;
        job.UpdateProgress(Stage, Percent(total - targets.Count, total));

        var lockDuration = request.LockDuration > TimeSpan.Zero ? request.LockDuration : FallbackLockDuration;

        var result = await replayer.Replay(
            request.ConnectionConfig.ToConnectionInfo(),
            ToSource(request.Source),
            targets,
            request.MaxMessagesToReceive,
            lockDuration,
            async batchProgress =>
            {
                var merged = Merge(previous, batchProgress);
                job.RecordReplayProgress(merged);
                job.UpdateProgress(Stage, Percent(merged.HandledSequenceNumbers!.Count, total));
                // The batch is already committed in Service Bus: save it even while the job is being cancelled, or a
                // restart would count these messages as not found
                await dbContext.SaveChangesAsync(CancellationToken.None);
            },
            ct);

        var merged = Merge(previous, result);
        if (merged.Failed > 0)
        {
            // Fail the stage so the job's retries (and later Resume) replay the failed messages; the replayed ones are
            // saved as handled, so they aren't sent again
            job.RecordReplayProgress(merged);
            await dbContext.SaveChangesAsync(CancellationToken.None);
            throw new InvalidOperationException(
                $"{merged.Failed} of {total} messages failed to replay. First failure: {merged.FirstFailure}");
        }

        job.UpdateProgress(Stage, 100);
        job.StageCompleted(merged);
    }

    private static ReplayMessagesJobResponse Merge(ReplayMessagesJobResponse? previous, DlqReplayResult attempt)
    {
        // Replayed/skipped messages accumulate across runs; failed, not found and unreachable are retried by the
        // next run, so the latest run counts
        IReadOnlyList<long> handled =
        [
            .. previous?.HandledSequenceNumbers ?? [],
            .. attempt.ReplayedSequenceNumbers ?? [],
            .. attempt.SkippedSequenceNumbers ?? []
        ];
        var firstFailure = attempt.Failures.FirstOrDefault() is { } failure
            ? $"seq {failure.SequenceNumber}: {failure.Reason}"
            : null;

        return new ReplayMessagesJobResponse(
            (previous?.Replayed ?? 0) + attempt.Replayed,
            attempt.Failed,
            attempt.NotFound,
            attempt.Unreachable,
            (previous?.Skipped ?? 0) + attempt.Skipped,
            handled,
            firstFailure);
    }

    private static int Percent(int done, int total) => total == 0 ? 100 : (int)(done * 100L / total);

    private static DlqReplaySource ToSource(ResourceTarget target) =>
        target switch
        {
            ResourceTarget.Queue queue => new DlqReplaySource.Queue(queue.QueueName),
            ResourceTarget.TopicSubscription subscription => new DlqReplaySource.Subscription(subscription.TopicName, subscription.SubscriptionName),
            _ => throw new ArgumentOutOfRangeException(nameof(target))
        };
}
