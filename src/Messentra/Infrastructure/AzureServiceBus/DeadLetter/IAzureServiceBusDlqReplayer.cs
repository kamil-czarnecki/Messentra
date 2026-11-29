namespace Messentra.Infrastructure.AzureServiceBus.DeadLetter;

public interface IAzureServiceBusDlqReplayer
{
    /// <summary>
    /// Resends the dead-lettered messages with the given sequence numbers to their queue (or the topic of a
    /// subscription) and completes the originals. Each received batch's targets are moved in one transaction (copies
    /// sent as one batch, originals completed in parallel); <paramref name="onBatchCommitted"/> receives the
    /// cumulative result after every committed batch so the caller can persist progress. Other messages are held
    /// locked (renewed before half of <paramref name="lockDuration"/> has passed) and abandoned at the end.
    /// </summary>
    Task<DlqReplayResult> Replay(
        ConnectionInfo info,
        DlqReplaySource source,
        IReadOnlyCollection<long> targetSequenceNumbers,
        int maxMessagesToReceive,
        TimeSpan lockDuration,
        Func<DlqReplayResult, Task> onBatchCommitted,
        CancellationToken ct);
}
