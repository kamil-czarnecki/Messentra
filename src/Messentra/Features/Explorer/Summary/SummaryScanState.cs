namespace Messentra.Features.Explorer.Summary;

public sealed record SummaryScanState(bool IsScanning, int Requested, int Scanned, string? Error)
{
    public static readonly SummaryScanState Idle = new(false, 0, 0, null);
}
