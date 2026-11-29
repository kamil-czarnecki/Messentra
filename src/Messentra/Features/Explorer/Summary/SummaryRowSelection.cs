namespace Messentra.Features.Explorer.Summary;

/// <summary>One summary row (a group, or a DLQ reason/description row) chosen for Show messages or Replay.</summary>
public sealed record SummaryRowSelection(
    SummaryKey Key,
    string Title,
    IReadOnlyList<long> SequenceNumbers,
    int MaxScanPosition);
