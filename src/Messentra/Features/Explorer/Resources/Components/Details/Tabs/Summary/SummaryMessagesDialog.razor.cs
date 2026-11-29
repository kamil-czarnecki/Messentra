using Microsoft.AspNetCore.Components.Web;
using Mediator;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Explorer.Messages.FetchQueueMessages;
using Messentra.Features.Explorer.Messages.FetchSubscriptionMessages;
using Messentra.Features.Explorer.Summary;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Messentra.Features.Explorer.Resources.Components.Details.Tabs.Summary;

public partial class SummaryMessagesDialog
{
    private enum DetailState { None, Loading, Loaded, Gone, Error }

    private readonly MessageSummaryStore _store;
    private readonly IMediator _mediator;

    private IReadOnlyList<ScannedMessage> _messages = [];
    private ScannedMessage? _selected;
    private ServiceBusMessage? _shown;
    private DetailState _state = DetailState.None;
    private string? _error;

    public SummaryMessagesDialog(MessageSummaryStore store, IMediator mediator)
    {
        _store = store;
        _mediator = mediator;
    }

    [CascadingParameter]
    private IMudDialogInstance MudDialog { get; set; } = null!;

    [Parameter, EditorRequired]
    public SummaryRowSelection Selection { get; set; } = null!;

    [Parameter, EditorRequired]
    public ResourceTreeNode ResourceTreeNode { get; set; } = null!;

    protected override void OnParametersSet()
    {
        var sequenceNumbers = Selection.SequenceNumbers.ToHashSet();
        _messages = (_store.Get(Selection.Key)?.Messages ?? [])
            .Where(m => sequenceNumbers.Contains(m.BrokerProperties.SequenceNumber))
            .OrderBy(m => m.BrokerProperties.SequenceNumber)
            .ToList();
    }

    private string GoneText => Selection.Key.SubQueue == SubQueue.DeadLetter
        ? "This message is no longer in the dead-letter queue."
        : "This message is no longer in the queue.";

    private async Task OnRowKeyDownAsync(KeyboardEventArgs args, ScannedMessage message)
    {
        if (args.Key is "Enter" or " ")
            await OpenAsync(message);
    }

    private string RowClass(ScannedMessage message) =>
        message == _selected ? "summary-message-row summary-message-row-selected" : "summary-message-row";

    private async Task OpenAsync(ScannedMessage message)
    {
        _selected = message;

        if (message.Body is not null)
        {
            // A copy, so the display text built from the body isn't kept in the summary store (it can be several times
            // the body's size, outside the store's body budget)
            _shown = ToMessage(message.BrokerProperties, message.ApplicationProperties, message.Body.CopyForDisplay());
            _state = DetailState.Loaded;
            return;
        }

        _state = DetailState.Loading;
        StateHasChanged();

        ServiceBusMessage? peeked;
        try
        {
            peeked = await PeekAsync(message.BrokerProperties.SequenceNumber);
        }
        catch (Exception ex)
        {
            // A failed peek (network, expired token) must not take down the circuit
            if (_selected == message)
            {
                _error = ex.Message;
                _state = DetailState.Error;
            }
            return;
        }

        if (_selected != message)
            return;

        if (peeked is null || peeked.Message.BrokerProperties.SequenceNumber != message.BrokerProperties.SequenceNumber)
        {
            _shown = null;
            _state = DetailState.Gone;
            return;
        }

        _shown = ToMessage(peeked.Message.BrokerProperties, peeked.Message.ApplicationProperties, peeked.Message.Body);
        _state = DetailState.Loaded;
    }

    private async Task<ServiceBusMessage?> PeekAsync(long sequenceNumber)
    {
        var options = new FetchMessagesOptions(FetchMode.Peek, FetchReceiveMode.PeekLock, 1, sequenceNumber, TimeSpan.Zero, Selection.Key.SubQueue);
        var result = ResourceTreeNode switch
        {
            QueueTreeNode queue => await _mediator.Send(
                new FetchQueueMessagesQuery(queue.Resource.Name, queue.ConnectionConfig, options)),
            SubscriptionTreeNode subscription => await _mediator.Send(
                new FetchSubscriptionMessagesQuery(subscription.Resource.TopicName, subscription.Resource.Name, subscription.ConnectionConfig, options)),
            _ => []
        };

        return result.FirstOrDefault();
    }

    private static ServiceBusMessage ToMessage(
        BrokerProperties broker,
        IReadOnlyDictionary<string, object> applicationProperties,
        MessageBody body) =>
        new(new MessageDto(body, broker, applicationProperties), ReadOnlyMessageContext.Instance);

    private void Close() => MudDialog.Close();
}
