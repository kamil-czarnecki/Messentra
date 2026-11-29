using Messentra.Features.Explorer.Messages;

namespace Messentra.Features.Explorer.Summary;

/// <summary>A scanned message as kept by the summary; <see cref="Body"/> is null once the memory budget is used up.</summary>
public sealed record ScannedMessage(
    int ScanPosition,
    BrokerProperties BrokerProperties,
    IReadOnlyDictionary<string, object> ApplicationProperties,
    MessageBody? Body);

public sealed record SummaryErrorGroup(
    string? Reason,
    string? Description,
    int Count,
    IReadOnlyList<long> SequenceNumbers,
    int MaxScanPosition);

public sealed record SummaryGroup(
    IReadOnlyList<string?> Key,
    int Count,
    double Percent,
    IReadOnlyList<long> SequenceNumbers,
    int MaxScanPosition,
    IReadOnlyList<SummaryErrorGroup> Errors);
