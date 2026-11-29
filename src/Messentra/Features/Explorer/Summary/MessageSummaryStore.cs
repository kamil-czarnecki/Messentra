using Messentra.Features.Explorer.Messages;

namespace Messentra.Features.Explorer.Summary;

/// <summary>
/// Holds scanned summaries per resource for the lifetime of the app window, so they survive tab switches and page
/// navigation. Bodies are kept within a memory budget shared by all summaries; above it, the least recently used
/// other summaries lose their bodies first, then new bodies are no longer kept (they are peeked on demand).
/// </summary>
public sealed class MessageSummaryStore(long bodyBudgetBytes = MessageSummaryStore.DefaultBodyBudgetBytes, int recordCap = 50_000)
{
    /// <summary>Raw body bytes kept across all summaries; older summaries' bodies are dropped first beyond it.</summary>
    public const long DefaultBodyBudgetBytes = 500L * 1024 * 1024;

    private readonly Lock _lock = new();
    private readonly Dictionary<SummaryKey, Entry> _entries = [];
    private long _accessCounter;
    private long _totalBodyBytes;

    public event Action<SummaryKey>? Changed;

    /// <summary>Number of components listening for changes (diagnostics; a disposed view must stop listening).</summary>
    public int ListenerCount => Changed?.GetInvocationList().Length ?? 0;

    public int RecordCap => recordCap;

    public MessageSummary? Get(SummaryKey key)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(key, out var entry))
                return null;

            entry.LastAccess = ++_accessCounter;
            return entry.Snapshot();
        }
    }

    public MessageSummary Reset(SummaryKey key)
    {
        MessageSummary snapshot;
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out var old))
                _totalBodyBytes -= old.BodyBytes;

            var entry = new Entry(key, DateTime.UtcNow) { LastAccess = ++_accessCounter };
            _entries[key] = entry;
            snapshot = entry.Snapshot();
        }

        Changed?.Invoke(key);
        return snapshot;
    }

    /// <summary>Removes the summaries of every resource except the given one (both its Active and DLQ summaries stay).</summary>
    public void KeepOnly(string? connectionName, string? entityPath)
    {
        List<SummaryKey> removed;
        lock (_lock)
        {
            removed = _entries.Keys
                .Where(k => k.ConnectionName != connectionName || k.EntityPath != entityPath)
                .ToList();
            foreach (var key in removed)
            {
                _totalBodyBytes -= _entries[key].BodyBytes;
                _entries.Remove(key);
            }
        }

        foreach (var key in removed)
            Changed?.Invoke(key);
    }

    /// <returns>The number of messages added (already scanned sequence numbers are ignored).</returns>
    public int Append(SummaryKey key, IReadOnlyCollection<ServiceBusMessage> page)
    {
        var added = 0;
        lock (_lock)
        {
            // Summaries are created by Reset; a page for a removed summary (e.g. a scan still finishing after the
            // user selected another resource) is dropped
            if (!_entries.TryGetValue(key, out var entry))
                return 0;

            entry.LastAccess = ++_accessCounter;

            foreach (var message in page)
            {
                if (entry.Messages.Count >= recordCap)
                {
                    entry.IsAtRecordCap = true;
                    break;
                }

                var sequenceNumber = message.Message.BrokerProperties.SequenceNumber;
                if (!entry.SequenceNumbers.Add(sequenceNumber))
                    continue;

                var body = TryReserveBody(entry, message.Message.Body);
                entry.Messages.Add(new ScannedMessage(
                    entry.Messages.Count + 1,
                    message.Message.BrokerProperties,
                    message.Message.ApplicationProperties,
                    body));
                entry.LastSequenceNumber = Math.Max(entry.LastSequenceNumber ?? long.MinValue, sequenceNumber);
                added++;
            }

            if (entry.Messages.Count >= recordCap)
                entry.IsAtRecordCap = true;
        }

        Changed?.Invoke(key);
        return added;
    }

    private MessageBody? TryReserveBody(Entry entry, MessageBody body)
    {
        var size = (long)body.Length;
        if (_totalBodyBytes + size > bodyBudgetBytes)
            FreeBodiesOfOtherSummaries(entry, _totalBodyBytes + size - bodyBudgetBytes);

        if (_totalBodyBytes + size > bodyBudgetBytes)
        {
            entry.BodiesTruncated = true;
            return null;
        }

        _totalBodyBytes += size;
        entry.BodyBytes += size;
        return body;
    }

    private void FreeBodiesOfOtherSummaries(Entry current, long bytesNeeded)
    {
        foreach (var other in _entries.Values.Where(e => e != current && e.BodyBytes > 0).OrderBy(e => e.LastAccess))
        {
            if (bytesNeeded <= 0)
                return;

            for (var i = 0; i < other.Messages.Count; i++)
            {
                if (other.Messages[i].Body is not { } body)
                    continue;

                other.Messages[i] = other.Messages[i] with { Body = null };
                other.BodyBytes -= body.Length;
                _totalBodyBytes -= body.Length;
                bytesNeeded -= body.Length;
            }

            other.BodiesTruncated = true;
        }
    }

    private sealed class Entry(SummaryKey key, DateTime scannedAtUtc)
    {
        public List<ScannedMessage> Messages { get; } = [];
        public HashSet<long> SequenceNumbers { get; } = [];
        public long? LastSequenceNumber { get; set; }
        public long BodyBytes { get; set; }
        public bool BodiesTruncated { get; set; }
        public bool IsAtRecordCap { get; set; }
        public long LastAccess { get; set; }

        public MessageSummary Snapshot() =>
            new(key, scannedAtUtc, [.. Messages], LastSequenceNumber, BodyBytes, BodiesTruncated, IsAtRecordCap);
    }
}
