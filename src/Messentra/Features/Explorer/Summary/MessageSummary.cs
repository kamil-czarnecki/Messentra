namespace Messentra.Features.Explorer.Summary;

/// <summary>Snapshot of one summary as returned by <see cref="MessageSummaryStore.Get"/>.</summary>
public sealed record MessageSummary(
    SummaryKey Key,
    DateTime ScannedAtUtc,
    IReadOnlyList<ScannedMessage> Messages,
    long? LastSequenceNumber,
    long BodyBytes,
    bool BodiesTruncated,
    bool IsAtRecordCap);
