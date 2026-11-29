namespace Messentra.Infrastructure.AzureServiceBus.DeadLetter;

public abstract record DlqReplaySource
{
    public sealed record Queue(string QueueName) : DlqReplaySource;
    public sealed record Subscription(string TopicName, string SubscriptionName) : DlqReplaySource;
}

public sealed record DlqReplayFailure(long SequenceNumber, string Reason);

/// <param name="NotFound">Targets that are no longer in the dead-letter queue.</param>
/// <param name="Unreachable">
/// Targets still in the dead-letter queue that Service Bus didn't hand out: they sit behind more messages than it
/// lets one receiver hold locked (~4,500 measured on a Standard namespace).
/// </param>
public sealed record DlqReplayResult(
    int Replayed,
    int Failed,
    int NotFound,
    int Skipped,
    IReadOnlyList<DlqReplayFailure> Failures,
    IReadOnlyList<long>? ReplayedSequenceNumbers = null,
    IReadOnlyList<long>? SkippedSequenceNumbers = null,
    int Unreachable = 0);
