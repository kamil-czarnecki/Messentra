using Messentra.Domain;
using Messentra.Features.Jobs.Stages;
using Messentra.Features.Jobs.Stages.ReplayDeadLetteredMessages;

namespace Messentra.Features.Jobs.ReplayMessages;

public sealed class ReplayMessagesJob : TypedJob<ReplayMessagesJobRequest, ReplayMessagesJobResponse>,
    IHasReplayRequest,
    IStageCompletionHandler<ReplayMessagesJobResponse>
{
    public override IReadOnlyList<Type> Stages { get; } =
    [
        typeof(ReplayDeadLetteredMessagesStage<ReplayMessagesJob>)
    ];

    public ReplayMessagesJobRequest GetReplayRequest()
    {
        ArgumentNullException.ThrowIfNull(Input);
        return Input;
    }

    public ReplayMessagesJobResponse? GetReplayProgress() => Output;

    /// <summary>Records progress of a (possibly failed) attempt so a retry continues where it left off.</summary>
    public void RecordReplayProgress(ReplayMessagesJobResponse progress) => Output = progress;

    public void StageCompleted(ReplayMessagesJobResponse result) => Output = result;
}

/// <param name="Source">The dead-letter queue to replay from (<see cref="ResourceTarget.SubQueue"/> must be DeadLetter).</param>
/// <param name="SequenceNumbers">Exactly the messages the summary row contained when the replay was created.</param>
/// <param name="MaxMessagesToReceive">Receive cap: the row's scan depth plus a 10% margin.</param>
public sealed record ReplayMessagesJobRequest(
    ConnectionConfig ConnectionConfig,
    ResourceTarget Source,
    IReadOnlyList<long> SequenceNumbers,
    int MaxMessagesToReceive,
    string RowTitle,
    TimeSpan LockDuration);

/// <param name="HandledSequenceNumbers">Replayed or skipped in any run; a retry only handles the rest.</param>
/// <param name="Unreachable">Still dead-lettered but behind more messages than Service Bus hands out while they're locked.</param>
public sealed record ReplayMessagesJobResponse(
    int Replayed,
    int Failed,
    int NotFound,
    int Unreachable,
    int Skipped,
    IReadOnlyList<long>? HandledSequenceNumbers = null,
    string? FirstFailure = null);
