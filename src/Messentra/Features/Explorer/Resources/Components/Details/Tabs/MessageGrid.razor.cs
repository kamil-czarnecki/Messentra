using Fluxor;
using Mediator;
using Messentra.Features.Explorer.MessageGrid;
using Messentra.Features.Settings.UserSettings.GetUserSettings;
using Messentra.Features.Explorer.MessageGrid.State;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Explorer.Messages.ActionProgress;
using Messentra.Features.Explorer.Messages.FetchQueueMessages;
using Messentra.Features.Explorer.Messages.FetchSubscriptionMessages;
using Messentra.Features.Explorer.Messages.SendMessage;
using Messentra.Features.Jobs;
using Messentra.Features.Jobs.ExportSelectedMessages;
using Messentra.Features.Jobs.Stages;
using Messentra.Features.Layout.State;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;
using System.Collections.Concurrent;
using System.Globalization;

namespace Messentra.Features.Explorer.Resources.Components.Details.Tabs;

public partial class MessageGrid : IDisposable
{
    [Parameter, EditorRequired]
    public ResourceTreeNode ResourceTreeNode { get; init; } = null!;

    [Parameter]
    public SubQueue SubQueue { get; init; } = SubQueue.Active;

    [Parameter, EditorRequired]
    public EventCallback OnRefresh { get; set; }

    [Inject] private IState<MessageGridState> _messageGridState { get; set; } = null!;

    private MudMenu _columnMenu = null!;
    private ColumnConfig? _contextMenuColumn;

    private IReadOnlyList<ColumnView> Views => _messageGridState.Value.Views;
    private string ActiveViewId => _messageGridState.Value.ActiveViewId;
    private IReadOnlyList<ColumnConfig> Columns => _messageGridState.Value.Columns;

    private static readonly HashSet<string> DlqColumnIds =
        DefaultColumns.DlqColumns.Select(c => c.Id).ToHashSet();

    private IReadOnlyList<ColumnConfig> EffectiveColumns =>
        SubQueue == SubQueue.DeadLetter
            ? MergeDlqColumns(Columns)
            : Columns.Where(c => !DlqColumnIds.Contains(c.Id)).ToList();

    private static IReadOnlyList<ColumnConfig> MergeDlqColumns(IReadOnlyList<ColumnConfig> columns)
    {
        var nonDlq = columns.Where(c => !DlqColumnIds.Contains(c.Id)).ToList();
        var storedDlq = columns.Where(c => DlqColumnIds.Contains(c.Id)).ToList();
        var storedDlqIds = storedDlq.Select(c => c.Id).ToHashSet();
        var missingDlq = DefaultColumns.DlqColumns.Where(d => !storedDlqIds.Contains(d.Id));
        return nonDlq.Concat(storedDlq).Concat(missingDlq).OrderBy(c => c.Order).ToList();
    }

    private readonly IDialogService _dialogService;
    private readonly IMediator _mediator;
    private readonly IDispatcher _dispatcher;
    private readonly IJSRuntime _jsRuntime;

    private bool _isGridLoading;
    private bool _isFetchOngoing;
    private bool _actionOngoing;
    private bool _isGridFocused;
    private int _activePanelIndex;
    private ElementReference _gridContainer;
    private MudDataGrid<ServiceBusMessage> _grid = null!;
    private ServiceBusMessage? _lastSelected;
    private ResourceTreeNode? _previousResourceTreeNode;
    private CancellationTokenSource _resourceOperationCts = new();
    private List<ServiceBusMessage> _messages = [];
    private HashSet<ServiceBusMessage> _selectedMessages = [];
    private FetchMessagesOptions? _fetchMessagesOptions;
    private string _searchTerm = string.Empty;
    private int _searchFieldRenderKey;

    private string SearchTerm
    {
        get => _searchTerm;
        set
        {
            if (_searchTerm == value)
                return;

            _searchTerm = value;
            SyncHierarchyWithVisibleSelection();
        }
    }

    private bool IsReceiveAndDeleteMode =>
        _fetchMessagesOptions is { Mode: FetchMode.Receive, ReceiveMode: FetchReceiveMode.ReceiveAndDelete };

    private HashSet<ServiceBusMessage> SelectedItems
    {
        get
        {
            if (_selectedMessages.Count == 0)
                return [];

            var filteredSet = FilteredMessages.ToHashSet();
            return [.._selectedMessages.Where(filteredSet.Contains)];
        }
        set
        {
            var addedItem = value.Except(_selectedMessages).FirstOrDefault();
            if (addedItem != null)
                _lastSelected = addedItem;

            var filteredSet = FilteredMessages.ToHashSet();
            _selectedMessages = [.._selectedMessages.Where(m => !filteredSet.Contains(m)), ..value];
            var visibleSelectedMessages = value.Where(filteredSet.Contains).ToList();

            if (visibleSelectedMessages.Count == 1)
                _grid.ToggleHierarchyVisibilityAsync(visibleSelectedMessages[0]);
            else if (value.Count == 0 && _selectedMessages.Count == 1)
            {
                // Preserve detail-row expansion while the only selected message is temporarily hidden by filter.
            }
            else
                _grid.CollapseAllHierarchy();
        }
    }

    private List<ServiceBusMessage> FilteredMessages =>
        string.IsNullOrWhiteSpace(_searchTerm)
            ? _messages
            : _messages.Where(m => MatchesSearch(m, _searchTerm)).ToList();

    private void SyncHierarchyWithVisibleSelection()
    {
        if (_grid is null)
            return;

        var filteredSet = FilteredMessages.ToHashSet();
        var visibleSelectedMessages = _selectedMessages.Where(filteredSet.Contains).ToList();

        if (visibleSelectedMessages.Count == 1)
            _grid.ToggleHierarchyVisibilityAsync(visibleSelectedMessages[0]);
        else if (_selectedMessages.Count == 1)
        {
            // Keep current expansion state while the only selected item is temporarily hidden by filter.
        }
        else
            _grid.CollapseAllHierarchy();
    }

    private string ConnectionName => ResourceTreeNode switch
    {
        QueueTreeNode q => q.ConnectionName,
        SubscriptionTreeNode s => s.ConnectionName,
        _ => string.Empty
    };

    private string ResourceName => ResourceTreeNode switch
    {
        QueueTreeNode q => q.Resource.Name,
        SubscriptionTreeNode s => $"{s.Resource.TopicName}/{s.Resource.Name}",
        _ => ResourceTreeNode.GetType().Name
    };

    public MessageGrid(IDialogService dialogService, IMediator mediator, IDispatcher dispatcher, IJSRuntime jsRuntime)
    {
        _dialogService = dialogService;
        _mediator = mediator;
        _dispatcher = dispatcher;
        _jsRuntime = jsRuntime;
    }

    private string? ResourceKey(ResourceTreeNode? node) => node switch
    {
        QueueTreeNode q => $"queue:{q.ConnectionName}:{q.Resource.Name}:{SubQueue}",
        SubscriptionTreeNode s =>
            $"subscription:{s.ConnectionName}:{s.Resource.TopicName}:{s.Resource.Name}:{SubQueue}",
        _ => null
    };

    protected override void OnInitialized()
    {
        base.OnInitialized();
        _messageGridState.StateChanged += OnMessageGridStateChanged;
    }

    private void OnMessageGridStateChanged(object? sender, EventArgs e)
        => InvokeAsync(StateHasChanged);

    protected override void OnParametersSet()
    {
        var currentKey  = ResourceKey(ResourceTreeNode);
        var previousKey = ResourceKey(_previousResourceTreeNode);
        
        _previousResourceTreeNode = ResourceTreeNode;
        
        if (currentKey != null && currentKey == previousKey)
            return;

        _dispatcher.Dispatch(new SwitchMessageGridViewAction(ActiveViewId));

        var previousCts = _resourceOperationCts;
        _resourceOperationCts = new CancellationTokenSource();
        previousCts.Cancel();
        previousCts.Dispose();

        _messages = [];
        _selectedMessages = [];
        _lastSelected = null;
        _searchTerm = string.Empty;
        _searchFieldRenderKey++;
        _fetchMessagesOptions = null;
        _isGridLoading = false;
        _isFetchOngoing = false;
        _actionOngoing = false;
    }

    private void LogActivity(string level, string message) => LogActivity(ConnectionName, level, message);

    private void LogActivity(string connectionName, string level, string message)
    {
        _dispatcher.Dispatch(new LogActivityAction(new ActivityLogEntry(
            connectionName,
            level,
            message,
            DateTime.Now)));
    }

    private static DialogOptions ActionProgressDialogOptions() => new()
    {
        MaxWidth = MaxWidth.ExtraSmall,
        FullWidth = true,
        CloseButton = false,
        CloseOnEscapeKey = false,
        BackdropClick = false
    };

    private async Task ShowActionProgressDialog(
        string actionLabel,
        string actionIcon,
        string subLabel,
        int totalCount,
        Func<IProgress<ActionProgressUpdate>, CancellationToken, Task> onRunAction)
    {
        _actionOngoing = true;

        var parameters = new DialogParameters
        {
            [nameof(ActionProgressDialog.ActionLabel)] = actionLabel,
            [nameof(ActionProgressDialog.ActionIcon)] = actionIcon,
            [nameof(ActionProgressDialog.SubLabel)] = subLabel,
            [nameof(ActionProgressDialog.TotalCount)] = totalCount,
            [nameof(ActionProgressDialog.OnRunAction)] = onRunAction
        };

        var dialogRef = await _dialogService.ShowAsync<ActionProgressDialog>(
            string.Empty, parameters, ActionProgressDialogOptions());

        await dialogRef.Result;
        _actionOngoing = false;
    }

    private static async Task RunParallelAction(
        IReadOnlyList<ServiceBusMessage> messages,
        ConcurrentBag<ServiceBusMessage> successful,
        IProgress<ActionProgressUpdate> progress,
        CancellationToken ct,
        Func<ServiceBusMessage, CancellationToken, Task> operation)
    {
        var succeeded = 0;
        var failed = 0;
        var total = messages.Count;

        await Parallel.ForEachAsync(
            messages,
            new ParallelOptions { MaxDegreeOfParallelism = 100, CancellationToken = ct },
            async (message, innerCt) =>
            {
                string? failedId = null;
                string? failedReason = null;

                try
                {
                    await operation(message, innerCt);
                    Interlocked.Increment(ref succeeded);
                    successful.Add(message);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref failed);
                    failedId = message.Message.BrokerProperties.MessageId
                        ?? message.Message.BrokerProperties.SequenceNumber.ToString();
                    failedReason = ex.Message;
                }

                var pending = Math.Max(0, total - succeeded - failed);
                progress.Report(new ActionProgressUpdate(succeeded, failed, pending, failedId, failedReason));
            });
    }

    private void RemoveSuccessful(ConcurrentBag<ServiceBusMessage> successful)
    {
        if (successful.IsEmpty) return;
        _messages = _messages.Except(successful).ToList();
        _selectedMessages = [.._selectedMessages.Except(successful)];
    }

    private static DialogOptions CreateFetchDialogOptions() => new()
    {
        MaxWidth = MaxWidth.Small,
        FullWidth = true,
        CloseButton = true,
        CloseOnEscapeKey = true
    };

    private void SetFetchState(bool isLoading)
    {
        _isGridLoading = isLoading;
        _isFetchOngoing = isLoading;
    }

    private async Task<List<ServiceBusMessage>> FetchMessagesForCurrentResource(
        FetchMessagesOptions options,
        CancellationToken cancellationToken)
    {
        return ResourceTreeNode switch
        {
            QueueTreeNode queue =>
                (await _mediator.Send(new FetchQueueMessagesQuery(
                    QueueName: queue.Resource.Name,
                    ConnectionConfig: queue.ConnectionConfig,
                    Options: options), cancellationToken)).ToList(),

            SubscriptionTreeNode subscription =>
                (await _mediator.Send(new FetchSubscriptionMessagesQuery(
                    TopicName: subscription.Resource.TopicName,
                    SubscriptionName: subscription.Resource.Name,
                    ConnectionConfig: subscription.ConnectionConfig,
                    Options: options), cancellationToken)).ToList(),

            _ => throw new InvalidOperationException(
                $"Unsupported resource type: {ResourceTreeNode.GetType().Name}")
        };
    }

    public void Dispose()
    {
        _messageGridState.StateChanged -= OnMessageGridStateChanged;
        _resourceOperationCts.Cancel();
        _resourceOperationCts.Dispose();
    }

    private string GetRowClass(ServiceBusMessage msg) =>
        _selectedMessages.Contains(msg)
            ? $"mud-table-row-selected row-seq-{msg.Message.BrokerProperties.SequenceNumber}"
            : $"row-seq-{msg.Message.BrokerProperties.SequenceNumber}";

    private static bool MatchesSearch(ServiceBusMessage msg, string term)
    {
        var t = term.Trim();
        var b = msg.Message.BrokerProperties;

        if (msg.Message.Body.Text.Contains(t, StringComparison.OrdinalIgnoreCase))
            return true;

        if (b.SequenceNumber.ToString().Contains(t, StringComparison.OrdinalIgnoreCase)) return true;
        if (b.DeliveryCount.ToString().Contains(t, StringComparison.OrdinalIgnoreCase)) return true;
        if (b.EnqueuedTimeUtc.ToString(CultureInfo.InvariantCulture).Contains(t, StringComparison.OrdinalIgnoreCase)) return true;

        var strings = new[]
        {
            b.MessageId, b.CorrelationId, b.SessionId, b.ReplyToSessionId,
            b.Label, b.To, b.ReplyTo, b.PartitionKey, b.ContentType,
            b.DeadLetterReason, b.DeadLetterErrorDescription
        };

        if (strings.Any(s => s?.Contains(t, StringComparison.OrdinalIgnoreCase) == true))
            return true;

        return msg.Message.ApplicationProperties
            .Any(kv =>
                kv.Key.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                (kv.Value.ToString() ?? string.Empty).Contains(t, StringComparison.OrdinalIgnoreCase));
    }

    private void OnRowClick(ServiceBusMessage message)
    {
        SelectedItems = [message];
    }

    private async Task OnKeyUpPressed()
    {
        if (!_isGridFocused || _messages.Count == 0)
            return;

        await _gridContainer.FocusAsync();

        if (_lastSelected is null)
        {
            SelectedItems = [_messages[0]];
            return;
        }

        var index = Math.Max(0, FilteredMessages.IndexOf(_lastSelected) - 1);
        SelectedItems = [FilteredMessages[index]];
        await _jsRuntime.InvokeVoidAsync("messentra.scrollRowNearTop",
            ".message-grid",
            $".row-seq-{FilteredMessages[index].Message.BrokerProperties.SequenceNumber}",
            index,
            36,
            3);
    }

    private async Task OnKeyDownPressed()
    {
        if (!_isGridFocused || _messages.Count == 0)
            return;

        await _gridContainer.FocusAsync();

        if (_lastSelected is null)
        {
            SelectedItems = [_messages[0]];
            return;
        }

        var index = Math.Min(FilteredMessages.Count - 1, FilteredMessages.IndexOf(_lastSelected) + 1);
        SelectedItems = [FilteredMessages[index]];
        await _jsRuntime.InvokeVoidAsync("messentra.scrollRowNearTop",
            ".message-grid",
            $".row-seq-{FilteredMessages[index].Message.BrokerProperties.SequenceNumber}",
            index,
            36,
            3);
    }

    private async Task OnFetchMessagesClicked()
    {
        var settings = await _mediator.Send(new GetUserSettingsQuery());
        var options = CreateFetchDialogOptions();

        var parameters = new DialogParameters
        {
            [nameof(FetchMessagesOptionsDialog.DefaultMessageCount)] = settings.DefaultMessageCount
        };

        var dialogRef = await _dialogService.ShowAsync<FetchMessagesOptionsDialog>("Fetch Messages", parameters, options);
        var result = await dialogRef.Result;

        if (result is { Canceled: false, Data: FetchMessagesOptions optionsData })
        {
            SetFetchState(true);
            _selectedMessages = [];
            _searchTerm = string.Empty;
            _searchFieldRenderKey++;

            var optionsWithSubQueue = optionsData with { SubQueue = SubQueue };
            var cancellationToken = _resourceOperationCts.Token;
            // Navigation can switch resource (and connection) while the fetch runs, so every log entry and
            // state update below must refer to the resource the fetch was started for.
            var connectionName = ConnectionName;
            var resourceName = ResourceName;

            try
            {
                LogActivity(connectionName, "Debug", $"Fetching messages from '{resourceName}'...");

                var fetchedMessages = await FetchMessagesForCurrentResource(optionsWithSubQueue, cancellationToken);

                // Canceled by navigating to another resource: never show these messages in that resource's grid
                if (cancellationToken.IsCancellationRequested)
                {
                    LogActivity(connectionName, "Warning", $"Fetching messages canceled for '{resourceName}'.");

                    if (optionsWithSubQueue is { Mode: FetchMode.Receive, ReceiveMode: FetchReceiveMode.ReceiveAndDelete } &&
                        fetchedMessages.Count > 0)
                    {
                        LogActivity(connectionName, "Warning",
                            $"{fetchedMessages.Count} message(s) already received and deleted from '{resourceName}' were discarded.");
                    }

                    return;
                }

                _messages = fetchedMessages;
                LogActivity(connectionName, "Info", $"Fetched {_messages.Count} message(s) from '{resourceName}'.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                LogActivity(connectionName, "Warning", $"Fetching messages canceled for '{resourceName}'.");
            }
            catch (Exception ex)
            {
                LogActivity(connectionName, "Error", $"Fetching messages from '{resourceName}' failed: {ex.Message}");
            }
            finally
            {
                // After navigation the grid state belongs to the new resource (already reset in OnParametersSet),
                // so a canceled fetch must not touch its fetch mode, loading flags or trigger its refresh.
                if (!cancellationToken.IsCancellationRequested)
                {
                    _fetchMessagesOptions = optionsWithSubQueue;
                    SetFetchState(false);

                    if (IsReceiveAndDeleteMode)
                        await OnRefresh.InvokeAsync();
                }
            }
        }
    }

    private async Task OnExportSelectedClicked()
    {
        var selectedList = _selectedMessages
            .OrderBy(x => x.Message.BrokerProperties.SequenceNumber)
            .ToList();

        var count = selectedList.Count;
        var confirm = await _dialogService.ShowMessageBoxAsync(
            "Export Selected Messages",
            $"This will export {count} selected message(s) from '{ResourceName}'. No messages will be lost. Continue?",
            yesText: "Export",
            cancelText: "Cancel");

        if (confirm != true)
            return;

        _actionOngoing = true;

        try
        {
            var dtos = selectedList
                .Select(x => ServiceBusMessageDto.From(x.Message))
                .ToList();

            var resourceLabel = $"{ResourceName}-{SubQueue}";

            _dispatcher.Dispatch(new EnqueueExportSelectedMessagesAction(
                new ExportSelectedMessagesJobRequest(dtos, resourceLabel)));

            LogActivity("Info", $"Export job enqueued for {count} selected message(s) from '{ResourceName}' ({SubQueue}). Go to Jobs menu to monitor progress.");
        }
        catch (Exception ex)
        {
            LogActivity("Error", $"Exporting messages from '{ResourceName}' failed: {ex.Message}");
        }
        finally
        {
            _actionOngoing = false;
        }
    }

    private async Task OnResendClicked(bool autoComplete)
    {
        var selectedList = _selectedMessages
            .OrderBy(x => x.Message.BrokerProperties.SequenceNumber)
            .ToList();

        var dialogOptions = new DialogOptions
        {
            MaxWidth = MaxWidth.ExtraLarge,
            FullWidth = true,
            CloseButton = true,
            CloseOnEscapeKey = true
        };

        var parameters = new DialogParameters
        {
            [nameof(ResendMessagesDialog.Messages)] = selectedList,
            [nameof(ResendMessagesDialog.ResourceTreeNode)] = ResourceTreeNode
        };

        var dialogRef = await _dialogService.ShowAsync<ResendMessagesDialog>("Resend Messages", parameters, dialogOptions);
        var result = await dialogRef.Result;

        if (result is not { Canceled: false, Data: IReadOnlyList<SendMessageBatchItem> batchItems })
            return;

        var successful = new ConcurrentBag<ServiceBusMessage>();
        var count = selectedList.Count;

        await ShowActionProgressDialog(
            actionLabel: "Resend",
            actionIcon: Icons.Material.Filled.MoveUp,
            subLabel: ResourceName,
            totalCount: count,
            onRunAction: async (progress, ct) =>
            {
                const int resendChunkSize = 200;

                var succeeded = 0;
                var failed = 0;
                var selectedBySequenceNumber = selectedList
                    .ToDictionary(x => x.Message.BrokerProperties.SequenceNumber);
                var addedSuccessfulSequenceNumbers = new HashSet<long>();

                // Counter changes and their progress report happen under one lock, so every report is a consistent
                // snapshot (the dialog drops updates whose total goes backwards) and reports are posted in order.
                // Like RunParallelAction, every failure is reported in its own update so the dialog lists each one.
                var progressLock = new Lock();

                void ReportProgress(int sentDelta = 0, int failedDelta = 0, string? failedMessageId = null, string? failedReason = null)
                {
                    lock (progressLock)
                    {
                        succeeded += sentDelta;
                        failed += failedDelta;
                        progress.Report(new ActionProgressUpdate(
                            succeeded,
                            failed,
                            Math.Max(0, count - succeeded - failed),
                            failedMessageId,
                            failedReason));
                    }
                }

                string FailedMessageId(long sequenceNumber) =>
                    selectedBySequenceNumber.GetValueOrDefault(sequenceNumber)?.Message.BrokerProperties.MessageId
                    ?? sequenceNumber.ToString();

                progress.Report(new ActionProgressUpdate(0, 0, count));

                foreach (var batchChunk in batchItems.Chunk(resendChunkSize))
                {
                    ct.ThrowIfCancellationRequested();

                    var resendResult = await _mediator.Send(
                        new SendMessagesCommand(ResourceTreeNode, batchChunk), ct);

                    // With auto-complete a resend only succeeds once its original is completed, so sent messages stay
                    // pending until then (a cancellation must not leave not-completed originals counted as successes)
                    ReportProgress(autoComplete ? 0 : resendResult.SentCount, resendResult.FailedCount);

                    foreach (var error in resendResult.Errors)
                        ReportProgress(failedMessageId: FailedMessageId(error.SourceSequenceNumber), failedReason: error.Message);

                    if (resendResult.FailedCount > 0 && resendResult.Errors.Count == 0)
                        ReportProgress(failedMessageId: "unknown", failedReason: "Unknown error");

                    var chunkResentMessages = resendResult.SentSequenceNumbers
                        .Select(selectedBySequenceNumber.GetValueOrDefault)
                        .Where(message => message is not null)
                        .Cast<ServiceBusMessage>()
                        .ToList();

                    if (autoComplete && chunkResentMessages.Count > 0)
                    {
                        await Parallel.ForEachAsync(
                            chunkResentMessages,
                            new ParallelOptions { MaxDegreeOfParallelism = 100, CancellationToken = ct },
                            async (message, innerCt) =>
                            {
                                try
                                {
                                    await message.MessageContext.Complete(innerCt);

                                    var sequenceNumber = message.Message.BrokerProperties.SequenceNumber;
                                    lock (addedSuccessfulSequenceNumbers)
                                    {
                                        if (addedSuccessfulSequenceNumbers.Add(sequenceNumber))
                                            successful.Add(message);
                                    }

                                    ReportProgress(sentDelta: 1);
                                }
                                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                                {
                                    throw;
                                }
                                catch (Exception ex)
                                {
                                    // The copy was sent but the original stays on the broker (e.g. its lock
                                    // expired) - report it as failed so the duplicate does not go unnoticed.
                                    ReportProgress(
                                        failedDelta: 1,
                                        failedMessageId: FailedMessageId(message.Message.BrokerProperties.SequenceNumber),
                                        failedReason: $"Resent, but completing the original message failed: {ex.Message}");
                                }
                            });
                    }
                    else
                    {
                        foreach (var message in chunkResentMessages)
                        {
                            var sequenceNumber = message.Message.BrokerProperties.SequenceNumber;
                            if (addedSuccessfulSequenceNumbers.Add(sequenceNumber))
                                successful.Add(message);
                        }
                    }

                    ReportProgress();
                }


                if (failed == 0)
                    LogActivity("Info", $"Resent {succeeded}/{count} message(s) from '{ResourceName}'.");
                else
                    LogActivity("Warning", $"Resent {succeeded}/{count} message(s) from '{ResourceName}'. Failed: {failed}.");
            });

        RemoveSuccessful(successful);
        await OnRefresh.InvokeAsync();
    }

    private async Task OnCompleteClicked()
    {
        var messages = _selectedMessages.ToList();
        var successful = new ConcurrentBag<ServiceBusMessage>();

        await ShowActionProgressDialog(
            actionLabel: "Complete",
            actionIcon: Icons.Material.Filled.Check,
            subLabel: ResourceName,
            totalCount: messages.Count,
            onRunAction: (progress, ct) =>
                RunParallelAction(messages, successful, progress, ct,
                    (msg, innerCt) => msg.MessageContext.Complete(innerCt)));

        RemoveSuccessful(successful);
        LogActivity("Info", $"Completed {successful.Count}/{messages.Count} message(s) from '{ResourceName}'.");
        await OnRefresh.InvokeAsync();
    }

    private async Task OnAbandonClicked()
    {
        var messages = _selectedMessages.ToList();
        var successful = new ConcurrentBag<ServiceBusMessage>();

        await ShowActionProgressDialog(
            actionLabel: "Abandon",
            actionIcon: Icons.Material.Filled.LockOpen,
            subLabel: ResourceName,
            totalCount: messages.Count,
            onRunAction: (progress, ct) =>
                RunParallelAction(messages, successful, progress, ct,
                    (msg, innerCt) => msg.MessageContext.Abandon(innerCt)));

        RemoveSuccessful(successful);
        LogActivity("Info", $"Abandoned {successful.Count}/{messages.Count} message(s) from '{ResourceName}'.");
        await OnRefresh.InvokeAsync();
    }

    private async Task OnDeadLetterClicked()
    {
        var messages = _selectedMessages.ToList();
        var successful = new ConcurrentBag<ServiceBusMessage>();

        await ShowActionProgressDialog(
            actionLabel: "Dead-letter",
            actionIcon: Icons.Material.Filled.Delete,
            subLabel: ResourceName,
            totalCount: messages.Count,
            onRunAction: (progress, ct) =>
                RunParallelAction(messages, successful, progress, ct,
                    (msg, innerCt) => msg.MessageContext.DeadLetter(innerCt)));

        RemoveSuccessful(successful);
        LogActivity("Info", $"Dead-lettered {successful.Count}/{messages.Count} message(s) from '{ResourceName}'.");
        await OnRefresh.InvokeAsync();
    }

    internal static string GetCellValue(ServiceBusMessage msg, ColumnConfig col)
    {
        if (col.Source == ColumnSource.AppProperty)
        {
            msg.Message.ApplicationProperties.TryGetValue(col.PropertyKey, out var appVal);
            return appVal?.ToString() ?? string.Empty;
        }

        var b = msg.Message.BrokerProperties;
        return col.PropertyKey switch
        {
            "SequenceNumber" => b.SequenceNumber.ToString(),
            "MessageId" => b.MessageId ?? string.Empty,
            "Label" => b.Label ?? string.Empty,
            "EnqueuedTimeUtc" => b.EnqueuedTimeUtc.ToString(CultureInfo.InvariantCulture),
            "DeliveryCount" => b.DeliveryCount.ToString(),
            "CorrelationId" => b.CorrelationId ?? string.Empty,
            "SessionId" => b.SessionId ?? string.Empty,
            "ReplyToSessionId" => b.ReplyToSessionId ?? string.Empty,
            "ScheduledEnqueueTimeUtc" => b.ScheduledEnqueueTimeUtc.ToString(CultureInfo.InvariantCulture),
            "TimeToLive" => b.TimeToLive.ToString(),
            "LockedUntilUtc" => b.LockedUntilUtc.ToString(CultureInfo.InvariantCulture),
            "ExpiresAtUtc" => b.ExpiresAtUtc.ToString(CultureInfo.InvariantCulture),
            "To" => b.To ?? string.Empty,
            "ReplyTo" => b.ReplyTo ?? string.Empty,
            "PartitionKey" => b.PartitionKey ?? string.Empty,
            "ContentType" => b.ContentType ?? string.Empty,
            "DeadLetterReason" => b.DeadLetterReason ?? string.Empty,
            "DeadLetterErrorDescription" => b.DeadLetterErrorDescription ?? string.Empty,
            _ => string.Empty
        };
    }

    internal static object GetSortValue(ServiceBusMessage msg, ColumnConfig col)
    {
        if (col.Source == ColumnSource.AppProperty)
        {
            msg.Message.ApplicationProperties.TryGetValue(col.PropertyKey, out var raw);
            
            switch (raw)
            {
                case DateTime dt:
                    return dt;
                case DateTimeOffset dto:
                    return dto.UtcDateTime;
            }

            var str = raw?.ToString() ?? string.Empty;

            if (DateTime.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDt))
                return parsedDt;
            
            if (long.TryParse(str, out var l)) 
                return l;
            
            if (double.TryParse(str, NumberStyles.Any, CultureInfo.InvariantCulture, out var d))
                return d;
            
            return str;
        }

        var b = msg.Message.BrokerProperties;
        
        return col.PropertyKey switch
        {
            "SequenceNumber" => b.SequenceNumber,
            "DeliveryCount" => b.DeliveryCount,
            "EnqueuedTimeUtc" => b.EnqueuedTimeUtc,
            "ScheduledEnqueueTimeUtc" => b.ScheduledEnqueueTimeUtc,
            "LockedUntilUtc" => b.LockedUntilUtc,
            "ExpiresAtUtc" => b.ExpiresAtUtc,
            "TimeToLive" => b.TimeToLive,
            _ => GetCellValue(msg, col)
        };
    }

    private async Task OnColumnHeaderRightClick(MouseEventArgs e, ColumnConfig col)
    {
        _contextMenuColumn = col;
        await _columnMenu.OpenMenuAsync(e);
    }

    private async Task OnAddColumnMenuItemClicked()
    {
        var options = new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true };
        var parameters = new DialogParameters
        {
            [nameof(AddColumnDialog.ExistingColumns)] = EffectiveColumns
        };
        var dialog = await _dialogService.ShowAsync<AddColumnDialog>("Add Column", parameters, options);
        var result = await dialog.Result;
        
        if (result is { Canceled: false, Data: ColumnConfig newCol })
            _dispatcher.Dispatch(new AddMessageGridColumnAction(newCol));
    }

    private void OnRemoveColumnMenuItemClicked()
    {
        if (_contextMenuColumn is { IsRemovable: true })
            _dispatcher.Dispatch(new RemoveMessageGridColumnAction(_contextMenuColumn.Id));
    }

    private void OnSwitchViewClicked(string viewId)
        => _dispatcher.Dispatch(new SwitchMessageGridViewAction(viewId));

    private IReadOnlyList<ColumnConfig> GetColumnsInGridOrder()
    {
        var effectiveColumns = EffectiveColumns;
        var columnById = effectiveColumns.ToDictionary(c => c.Id);

        var orderedIds = _grid.RenderedColumns
            .Select(c => c.HeaderClass)
            .Where(h => h is not null && h.StartsWith("col-"))
            .Select(h => h?["col-".Length..])
            .ToList();

        if (orderedIds.Count == 0)
            return effectiveColumns;

        var ordered = orderedIds
            .Where(columnById.ContainsKey)
            .Select((id, i) => columnById[id] with { Order = i })
            .ToList();

        return ordered.Count > 0 ? ordered : effectiveColumns;
    }

    private void OnSaveCurrentViewClicked()
    {
        var currentOrder = GetColumnsInGridOrder();
        
        if (currentOrder.Count > 0)
            _dispatcher.Dispatch(new ReorderMessageGridColumnsAction(currentOrder));
        
        _dispatcher.Dispatch(new SaveCurrentMessageGridViewAction());
    }

    private async Task OnSaveViewAsClicked()
    {
        var existingNames = Views.Select(v => v.Name).ToList();
        var activeView = Views.FirstOrDefault(v => v.Id == ActiveViewId);
        var activeViewName = activeView is { IsBuiltIn: false } ? activeView.Name : string.Empty;

        var options = new DialogOptions { MaxWidth = MaxWidth.ExtraSmall, FullWidth = true, CloseButton = true, DefaultFocus = DefaultFocus.FirstChild };
        var parameters = new DialogParameters
        {
            [nameof(SaveViewAsDialog.InitialName)] = activeViewName,
            [nameof(SaveViewAsDialog.ExistingNames)] = existingNames
        };
        var dialog = await _dialogService.ShowAsync<SaveViewAsDialog>("Save View As", parameters, options);
        var result = await dialog.Result;
        
        if (result is { Canceled: false, Data: string name })
            _dispatcher.Dispatch(new SaveMessageGridViewAsAction(name));
    }

    private async Task OnDeleteViewClicked()
    {
        var viewName = Views.FirstOrDefault(v => v.Id == ActiveViewId)?.Name ?? ActiveViewId;
        var confirm = await _dialogService.ShowMessageBoxAsync(
            "Delete View",
            $"Delete view \"{viewName}\"? This cannot be undone.",
            yesText: "Delete",
            cancelText: "Cancel");
        
        if (confirm == true)
            _dispatcher.Dispatch(new DeleteMessageGridViewAction(ActiveViewId));
    }
}
