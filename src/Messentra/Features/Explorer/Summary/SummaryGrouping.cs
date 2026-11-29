namespace Messentra.Features.Explorer.Summary;

public static class SummaryGrouping
{
    public static IReadOnlyList<SummaryGroup> Group(
        IReadOnlyCollection<ScannedMessage> messages,
        IReadOnlyList<SummaryField> fields,
        bool breakDownByError)
    {
        var total = messages.Count;

        return messages
            .GroupBy(m => KeyOf(m, fields), KeyComparer.Instance)
            .Select(g =>
            {
                var items = g.ToList();
                return new SummaryGroup(
                    g.Key,
                    items.Count,
                    total == 0 ? 0 : items.Count * 100d / total,
                    items.Select(m => m.BrokerProperties.SequenceNumber).ToList(),
                    items.Max(m => m.ScanPosition),
                    breakDownByError ? ErrorsOf(items) : []);
            })
            .OrderByDescending(g => g.Count)
            .ToList();
    }

    private static IReadOnlyList<SummaryErrorGroup> ErrorsOf(IReadOnlyList<ScannedMessage> items) =>
        items
            .GroupBy(m => (m.BrokerProperties.DeadLetterReason, m.BrokerProperties.DeadLetterErrorDescription))
            .Select(g => new SummaryErrorGroup(
                g.Key.DeadLetterReason,
                g.Key.DeadLetterErrorDescription,
                g.Count(),
                g.Select(m => m.BrokerProperties.SequenceNumber).ToList(),
                g.Max(m => m.ScanPosition)))
            .OrderByDescending(e => e.Count)
            .ToList();

    private static string?[] KeyOf(ScannedMessage message, IReadOnlyList<SummaryField> fields) =>
        fields.Select(f => MessageFieldResolver.Resolve(message.BrokerProperties, message.ApplicationProperties, f)).ToArray();

    private sealed class KeyComparer : IEqualityComparer<string?[]>
    {
        public static readonly KeyComparer Instance = new();

        public bool Equals(string?[]? x, string?[]? y) =>
            x is not null && y is not null && x.SequenceEqual(y, StringComparer.Ordinal);

        public int GetHashCode(string?[] obj)
        {
            var hash = new HashCode();
            foreach (var part in obj)
                hash.Add(part, StringComparer.Ordinal);
            return hash.ToHashCode();
        }
    }
}
