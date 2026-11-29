using Messentra.Features.Explorer.Summary;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Messentra.Features.Explorer.Resources.Components.Details.Tabs.Summary;

public partial class ReplayConfirmationDialog
{
    [CascadingParameter]
    private IMudDialogInstance MudDialog { get; set; } = null!;

    [Parameter, EditorRequired]
    public SummaryRowSelection Selection { get; set; } = null!;

    [Parameter, EditorRequired]
    public ResourceTreeNode ResourceTreeNode { get; set; } = null!;

    [Parameter, EditorRequired]
    public DateTime ScannedAtUtc { get; set; }

    /// <summary>Messages of the row that were auto-forwarded from another entity; the job skips them.</summary>
    [Parameter]
    public int AutoForwardedCount { get; set; }

    private string TargetSentence =>
        ResourceTreeNode switch
        {
            SubscriptionTreeNode subscription =>
                $"It resends these messages to topic \"{subscription.Resource.TopicName}\" (every subscription on the topic receives a copy) and removes the originals from the dead-letter queue.",
            QueueTreeNode queue =>
                $"It resends these messages to queue \"{queue.Resource.Name}\" and removes the originals from the dead-letter queue.",
            _ => string.Empty
        };

    private void Confirm() => MudDialog.Close(DialogResult.Ok(true));

    private void Cancel() => MudDialog.Cancel();
}
