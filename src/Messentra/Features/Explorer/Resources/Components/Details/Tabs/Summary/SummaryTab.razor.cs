using System.Globalization;
using Messentra.Features.Explorer.MessageGrid;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Explorer.Summary;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Fluxor;
using Messentra.Features.Jobs;
using Messentra.Features.Jobs.ReplayMessages;
using Messentra.Features.Layout.State;
using MudBlazor;

namespace Messentra.Features.Explorer.Resources.Components.Details.Tabs.Summary;

public partial class SummaryTab
{
    private const string NotSet = "(not set)";
    private const string PartitionedReason = "Replay isn't supported for partitioned queues/topics";

    private readonly MessageSummaryService _summaryService;
    private readonly MessageSummaryStore _store;
    private readonly IDialogService _dialogService;
    private readonly IDispatcher _dispatcher;
    private readonly ISnackbar _snackbar;
    private readonly NavigationManager _navigation;
    private readonly IState<ResourceState> _resourceState;

    private SubQueue _subQueue = SubQueue.DeadLetter;
    private IReadOnlyList<SummaryField> _fields = [];
    private string? _newField;
    private int _scanCount = 1_000;
    private SummaryKey? _key;
    private MessageSummary? _summary;
    private IReadOnlyList<SummaryGroup> _groups = [];
    private SummaryScanState _scanState = SummaryScanState.Idle;
    private readonly HashSet<string> _expanded = [];

    public SummaryTab(
        MessageSummaryService summaryService,
        MessageSummaryStore store,
        IDialogService dialogService,
        IDispatcher dispatcher,
        ISnackbar snackbar,
        NavigationManager navigation,
        IState<ResourceState> resourceState)
    {
        _summaryService = summaryService;
        _store = store;
        _dialogService = dialogService;
        _dispatcher = dispatcher;
        _snackbar = snackbar;
        _navigation = navigation;
        _resourceState = resourceState;
    }

    [Parameter, EditorRequired]
    public ResourceTreeNode ResourceTreeNode { get; set; } = null!;

    private bool IsDeadLetter => _subQueue == SubQueue.DeadLetter;

    private bool HasScannedMessages => _summary is { Messages.Count: > 0 };

    private string GroupHeader => _fields.Count == 0 ? "Messages" : string.Join(" · ", _fields.Select(f => f.Name));

    private IEnumerable<SummaryField> Suggestions =>
        SummaryField.BrokerFields
            .Concat((_summary?.Messages ?? [])
                .Take(1_000)
                .SelectMany(m => m.ApplicationProperties.Keys)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(name => new SummaryField(ColumnSource.AppProperty, name)))
            .Where(s => !_fields.Contains(s));

    private string StatusLine
    {
        get
        {
            if (_summary is null)
                return string.Empty;

            var total = TotalInSubQueue();
            var line = $"Scanned {_summary.Messages.Count:N0} of {total:N0} messages ({_summary.BodyBytes / 1024d / 1024d:F1} MB) · at {_summary.ScannedAtUtc.ToLocalTime():HH:mm}";
            if (_summary.BodiesTruncated)
                line += " · bodies of further messages are loaded on demand";
            if (_summary.IsAtRecordCap)
                line += $" · Scan limit of {_store.RecordCap.ToString("N0", CultureInfo.InvariantCulture)} messages reached";
            return line;
        }
    }

    protected override void OnInitialized()
    {
        base.OnInitialized();
        _store.Changed += OnChanged;
        _summaryService.Changed += OnChanged;
    }

    protected override void OnParametersSet() => Refresh(reloadFields: true);

    private void OnChanged(SummaryKey key)
    {
        if (key != _key)
            return;

        InvokeAsync(() =>
        {
            Refresh(reloadFields: false);
            StateHasChanged();
        });
    }

    private void Refresh(bool reloadFields)
    {
        _key = MessageSummaryService.KeyFor(ResourceTreeNode, _subQueue);
        if (reloadFields)
            _fields = _summaryService.GetFields(_key);
        _summary = _store.Get(_key);
        _scanState = _summaryService.GetScanState(_key);
        _groups = _summary is null ? [] : SummaryGrouping.Group(_summary.Messages, _fields, breakDownByError: IsDeadLetter);
    }

    private void OnSubQueueChanged(SubQueue subQueue)
    {
        _subQueue = subQueue;
        _expanded.Clear();
        Refresh(reloadFields: true);
    }

    private void AddField()
    {
        var name = _newField?.Trim();
        if (string.IsNullOrEmpty(name))
            return;

        AddSuggestion(SummaryField.FromTypedName(name));
        _newField = null;
    }

    private void AddSuggestion(SummaryField field)
    {
        if (_fields.Contains(field) || _key is null)
            return;

        _fields = [.. _fields, field];
        _summaryService.SetFields(_key, _fields);
        Refresh(reloadFields: false);
    }

    private void RemoveField(SummaryField field)
    {
        if (_key is null)
            return;

        _fields = _fields.Where(f => f != field).ToList();
        _summaryService.SetFields(_key, _fields);
        Refresh(reloadFields: false);
    }

    private void OnFieldKeyUp(KeyboardEventArgs args)
    {
        if (args.Key == "Enter")
            AddField();
    }

    private void StartScan()
    {
        _expanded.Clear();
        _ = _summaryService.StartScan(ResourceTreeNode, _subQueue, Math.Max(1, _scanCount));
    }

    private void ScanNext() => _ = _summaryService.ScanNext(ResourceTreeNode, _subQueue, Math.Max(1, _scanCount));

    private void Cancel()
    {
        if (_key is not null)
            _summaryService.Cancel(_key);
    }

    private void ToggleExpanded(string groupKey)
    {
        if (!_expanded.Remove(groupKey))
            _expanded.Add(groupKey);
    }

    private SummaryRowSelection SelectionFor(SummaryGroup group) =>
        new(_key!, DisplayKey(group), group.SequenceNumbers, group.MaxScanPosition);

    private SummaryRowSelection SelectionFor(SummaryGroup group, SummaryErrorGroup error) =>
        new(_key!, $"{DisplayKey(group)} · {ErrorLabel(error)}", error.SequenceNumbers, error.MaxScanPosition);

    private async Task ShowMessagesAsync(SummaryRowSelection selection)
    {
        var parameters = new DialogParameters
        {
            [nameof(SummaryMessagesDialog.Selection)] = selection,
            [nameof(SummaryMessagesDialog.ResourceTreeNode)] = ResourceTreeNode
        };
        var options = new DialogOptions { MaxWidth = MaxWidth.Large, FullWidth = true, CloseOnEscapeKey = true };
        await _dialogService.ShowAsync<SummaryMessagesDialog>(selection.Title, parameters, options);
    }

    /// <returns>null when replay is allowed, otherwise the reason it is disabled.</returns>
    // No depth limit: a deep row whose held locks expire is retried by the job (and replayed messages are never duplicated)
    private string? ReplayBlockedReason(int maxScanPosition) => IsPartitioned() ? PartitionedReason : null;

    private bool IsPartitioned() =>
        ResourceTreeNode switch
        {
            QueueTreeNode queue => queue.Resource.Properties.EnablePartitioning,
            SubscriptionTreeNode subscription => _resourceState.Value.Namespaces
                .Where(ns => ns.ConnectionName == subscription.ConnectionName)
                .SelectMany(ns => ns.Topics.Values)
                .FirstOrDefault(topic => topic.Node.Resource.Name == subscription.Resource.TopicName)
                ?.Node.Resource.Properties.EnablePartitioning ?? false,
            _ => false
        };

    private async Task ReplayAsync(SummaryRowSelection selection)
    {
        if (_summary is null || ReplayBlockedReason(selection.MaxScanPosition) is not null)
            return;

        // The selected resource can change while the dialog is open: the job must replay the resource the row came from
        var connectionConfig = ResourceTreeNode.ConnectionConfig;
        var source = DeadLetterSource();
        var lockDuration = LockDuration();
        var connectionName = ConnectionName;
        var resourceName = ResourceName;

        var parameters = new DialogParameters
        {
            [nameof(ReplayConfirmationDialog.Selection)] = selection,
            [nameof(ReplayConfirmationDialog.ResourceTreeNode)] = ResourceTreeNode,
            [nameof(ReplayConfirmationDialog.ScannedAtUtc)] = _summary.ScannedAtUtc,
            [nameof(ReplayConfirmationDialog.AutoForwardedCount)] = CountAutoForwarded(selection)
        };
        var dialog = await _dialogService.ShowAsync<ReplayConfirmationDialog>(
            "Replay", parameters, new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true });
        var result = await dialog.Result;
        if (result is null || result.Canceled)
            return;

        _dispatcher.Dispatch(new EnqueueReplayMessagesAction(new ReplayMessagesJobRequest(
            connectionConfig,
            source,
            selection.SequenceNumbers,
            // Receive order isn't strict, so allow a margin beyond the row's depth (10%, at least 100 messages)
            (int)Math.Ceiling(selection.MaxScanPosition * 1.1) + 100,
            selection.Title,
            lockDuration)));

        _dispatcher.Dispatch(new LogActivityAction(new ActivityLogEntry(
            connectionName,
            "Info",
            $"Replay job enqueued for '{resourceName}' ({selection.SequenceNumbers.Count} messages). Go to Jobs menu to monitor progress.",
            DateTime.Now)));

        _snackbar.Add("Replay job created", Severity.Info, options =>
        {
            options.Action = "View in Jobs";
            options.OnClick = _ =>
            {
                _navigation.NavigateTo("/jobs");
                return Task.CompletedTask;
            };
        });
    }

    private int CountAutoForwarded(SummaryRowSelection selection)
    {
        var sequenceNumbers = selection.SequenceNumbers.ToHashSet();
        return _summary?.Messages.Count(m =>
            sequenceNumbers.Contains(m.BrokerProperties.SequenceNumber) &&
            !string.IsNullOrEmpty(m.BrokerProperties.DeadLetterSource)) ?? 0;
    }

    private TimeSpan LockDuration() =>
        ResourceTreeNode switch
        {
            QueueTreeNode queue => queue.Resource.Properties.LockDuration,
            SubscriptionTreeNode subscription => subscription.Resource.Properties.LockDuration,
            _ => TimeSpan.Zero
        };

    private ResourceTarget DeadLetterSource() =>
        ResourceTreeNode switch
        {
            QueueTreeNode queue => new ResourceTarget.Queue(queue.Resource.Name, SubQueue.DeadLetter),
            SubscriptionTreeNode subscription => new ResourceTarget.TopicSubscription(
                subscription.Resource.TopicName, subscription.Resource.Name, SubQueue.DeadLetter),
            _ => throw new InvalidOperationException("Replay is only supported for queues and subscriptions.")
        };

    private string ConnectionName =>
        ResourceTreeNode switch
        {
            QueueTreeNode queue => queue.ConnectionName,
            SubscriptionTreeNode subscription => subscription.ConnectionName,
            _ => string.Empty
        };

    private string ResourceName =>
        ResourceTreeNode switch
        {
            QueueTreeNode queue => queue.Resource.Name,
            SubscriptionTreeNode subscription => $"{subscription.Resource.TopicName}/{subscription.Resource.Name}",
            _ => string.Empty
        };

    private string DisplayKey(SummaryGroup group) =>
        _fields.Count == 0 ? "All messages" : string.Join(" · ", group.Key.Select(part => part ?? NotSet));

    private static string ErrorLabel(SummaryErrorGroup error) =>
        error.Description is null
            ? error.Reason ?? NotSet
            : $"{error.Reason ?? NotSet} · \"{error.Description}\"";

    private long TotalInSubQueue() =>
        ResourceTreeNode switch
        {
            QueueTreeNode queue => IsDeadLetter ? queue.Resource.Overview.MessageInfo.DeadLetter : queue.Resource.Overview.MessageInfo.Active,
            SubscriptionTreeNode subscription => IsDeadLetter ? subscription.Resource.Overview.MessageInfo.DeadLetter : subscription.Resource.Overview.MessageInfo.Active,
            _ => 0
        };

    // FluxorComponent is IAsyncDisposable, so Blazor never calls IDisposable.Dispose on it: unsubscribe here
    protected override async ValueTask DisposeAsyncCore(bool disposing)
    {
        if (disposing)
        {
            _store.Changed -= OnChanged;
            _summaryService.Changed -= OnChanged;
        }

        await base.DisposeAsyncCore(disposing);
    }
}
