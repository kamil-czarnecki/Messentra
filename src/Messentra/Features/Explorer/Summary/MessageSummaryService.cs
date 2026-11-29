using Mediator;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Explorer.Messages.FetchQueueMessages;
using Messentra.Features.Explorer.Messages.FetchSubscriptionMessages;
using Messentra.Features.Explorer.Resources;

namespace Messentra.Features.Explorer.Summary;

/// <summary>
/// Scans (peeks) a queue or subscription page by page into the <see cref="MessageSummaryStore"/>. Scans run detached
/// from the calling component, so they keep going while the user switches tabs or pages.
/// </summary>
public sealed class MessageSummaryService(IMediator mediator, MessageSummaryStore store) : IDisposable
{
    public const int PageSize = 250;

    private readonly Lock _lock = new();
    private readonly Dictionary<SummaryKey, Scan> _scans = [];
    private readonly Dictionary<SummaryKey, IReadOnlyList<SummaryField>> _fields = [];

    public event Action<SummaryKey>? Changed;

    /// <summary>Number of components listening for changes (diagnostics; a disposed view must stop listening).</summary>
    public int ListenerCount => Changed?.GetInvocationList().Length ?? 0;

    public static SummaryKey KeyFor(ResourceTreeNode node, SubQueue subQueue) =>
        node switch
        {
            QueueTreeNode queue => new SummaryKey(queue.ConnectionName, queue.Resource.Name, subQueue),
            SubscriptionTreeNode subscription => new SummaryKey(
                subscription.ConnectionName,
                $"{subscription.Resource.TopicName}/subscriptions/{subscription.Resource.Name}",
                subQueue),
            _ => throw new ArgumentOutOfRangeException(nameof(node), node.GetType().Name, "Only queues and subscriptions can be summarized.")
        };

    /// <summary>Grouping fields chosen for a resource, remembered so they come back when the user returns to the tab.</summary>
    public IReadOnlyList<SummaryField> GetFields(SummaryKey key)
    {
        lock (_lock)
            return _fields.TryGetValue(key, out var fields) ? fields : [];
    }

    public void SetFields(SummaryKey key, IReadOnlyList<SummaryField> fields)
    {
        lock (_lock)
            _fields[key] = fields;
    }

    public SummaryScanState GetScanState(SummaryKey key)
    {
        lock (_lock)
            return _scans.TryGetValue(key, out var scan) ? scan.State : SummaryScanState.Idle;
    }

    /// <summary>Starts a fresh summary from the oldest message. The returned task completes when the scan ends.</summary>
    public Task StartScan(ResourceTreeNode node, SubQueue subQueue, int count)
    {
        var key = KeyFor(node, subQueue);
        CancelRunning(key);
        store.Reset(key);
        return Run(node, subQueue, key, count, startSequence: null);
    }

    /// <summary>Continues after the last scanned message and adds to the existing summary.</summary>
    public Task ScanNext(ResourceTreeNode node, SubQueue subQueue, int count)
    {
        var key = KeyFor(node, subQueue);
        CancelRunning(key);
        var last = store.Get(key)?.LastSequenceNumber;
        return Run(node, subQueue, key, count, last + 1);
    }

    public void Cancel(SummaryKey key) => CancelRunning(key);

    /// <summary>
    /// Keeps only the summaries of the selected resource: summaries of other resources are dropped and their scans
    /// cancelled, so memory is held for at most one resource. Pass null (or a non-queue/subscription node) to drop all.
    /// </summary>
    public void KeepOnlyResource(ResourceTreeNode? node)
    {
        var keep = node is QueueTreeNode or SubscriptionTreeNode ? KeyFor(node, SubQueue.Active) : null;

        lock (_lock)
        {
            foreach (var (key, scan) in _scans.Where(s => s.Key.ConnectionName != keep?.ConnectionName || s.Key.EntityPath != keep?.EntityPath))
                scan.Cts.Cancel();
        }

        store.KeepOnly(keep?.ConnectionName, keep?.EntityPath);
    }

    /// <summary>
    /// Cancels all running scans when the scope (the app's circuit) ends, so they stop fetching and release what they
    /// hold instead of running on to their requested count.
    /// </summary>
    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var scan in _scans.Values)
                scan.Cts.Cancel();
        }
    }

    private void CancelRunning(SummaryKey key)
    {
        lock (_lock)
        {
            if (_scans.TryGetValue(key, out var scan))
                scan.Cts.Cancel();
        }
    }

    private Task Run(ResourceTreeNode node, SubQueue subQueue, SummaryKey key, int count, long? startSequence)
    {
        var scan = new Scan(new CancellationTokenSource(), new SummaryScanState(true, count, 0, null));
        lock (_lock)
            _scans[key] = scan;
        Changed?.Invoke(key);

        return Task.Run(async () =>
        {
            var scanned = 0;
            string? error = null;
            var next = startSequence;
            try
            {
                while (scanned < count && !scan.Cts.IsCancellationRequested)
                {
                    var page = await Fetch(node, subQueue, Math.Min(PageSize, count - scanned), next, scan.Cts.Token);
                    if (page.Count == 0)
                        break;

                    // A replaced or cancelled scan's late page must not land in the newer summary
                    if (!TryAppend(key, scan, page, out var added))
                        break;

                    scanned += added;
                    // No new messages (all already scanned) means there's nothing further to read
                    if (added == 0)
                        break;

                    next = page.Max(m => m.Message.BrokerProperties.SequenceNumber) + 1;
                    Update(key, scan, new SummaryScanState(true, count, scanned, null));

                    if (store.Get(key)?.IsAtRecordCap == true)
                        break;
                }
            }
            catch (OperationCanceledException) when (scan.Cts.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            Update(key, scan, new SummaryScanState(false, count, scanned, error));
        });
    }

    private bool TryAppend(SummaryKey key, Scan scan, IReadOnlyCollection<ServiceBusMessage> page, out int added)
    {
        lock (_lock)
        {
            if (scan.Cts.IsCancellationRequested || !_scans.TryGetValue(key, out var current) || current != scan)
            {
                added = 0;
                return false;
            }

            added = store.Append(key, page);
            return true;
        }
    }

    private void Update(SummaryKey key, Scan scan, SummaryScanState state)
    {
        lock (_lock)
        {
            // A newer scan for the same key owns the state now
            if (!_scans.TryGetValue(key, out var current) || current != scan)
                return;

            scan.State = state;
        }

        Changed?.Invoke(key);
    }

    private async Task<IReadOnlyCollection<ServiceBusMessage>> Fetch(
        ResourceTreeNode node,
        SubQueue subQueue,
        int count,
        long? startSequence,
        CancellationToken ct)
    {
        var options = new FetchMessagesOptions(FetchMode.Peek, FetchReceiveMode.PeekLock, count, startSequence, TimeSpan.Zero, subQueue);

        return node switch
        {
            QueueTreeNode queue => await mediator.Send(
                new FetchQueueMessagesQuery(queue.Resource.Name, queue.ConnectionConfig, options), ct),
            SubscriptionTreeNode subscription => await mediator.Send(
                new FetchSubscriptionMessagesQuery(subscription.Resource.TopicName, subscription.Resource.Name, subscription.ConnectionConfig, options), ct),
            _ => []
        };
    }

    private sealed class Scan(CancellationTokenSource cts, SummaryScanState state)
    {
        public CancellationTokenSource Cts { get; } = cts;
        public SummaryScanState State { get; set; } = state;
    }
}
