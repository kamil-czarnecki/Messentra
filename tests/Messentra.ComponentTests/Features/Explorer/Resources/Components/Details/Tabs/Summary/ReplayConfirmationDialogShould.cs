using Bunit;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Explorer.Resources;
using Messentra.Features.Explorer.Resources.Components.Details.Tabs.Summary;
using Messentra.Features.Explorer.Summary;
using Shouldly;
using Xunit;

namespace Messentra.ComponentTests.Features.Explorer.Resources.Components.Details.Tabs.Summary;

public sealed class ReplayConfirmationDialogShould : SummaryTabTestBase
{
    private static readonly DateTime ScannedAt = new(2026, 11, 29, 13, 32, 0, DateTimeKind.Utc);

    [Fact]
    public void ShowTopicFanOutWarning_ForSubscription()
    {
        // Arrange
        var node = Subscription(topic: "orders-topic");

        // Act
        var cut = RenderConfirmation(node, 80);

        // Assert
        MudDialog.Markup.ShouldContain("Replay 80 dead-lettered messages?");
        cut.Markup.ShouldContain("It resends these messages to topic \"orders-topic\" (every subscription on the topic receives a copy) and removes the originals from the dead-letter queue.");
    }

    [Fact]
    public void ShowQueueTarget_ForQueue()
    {
        // Arrange
        var node = Queue("orders");

        // Act
        var cut = RenderConfirmation(node, 3);

        // Assert
        cut.Markup.ShouldContain("It resends these messages to queue \"orders\" and removes the originals from the dead-letter queue.");
        cut.Markup.ShouldNotContain("every subscription");
    }

    [Fact]
    public void ShowScanTime()
    {
        // Arrange
        var node = Queue();

        // Act
        var cut = RenderConfirmation(node, 1);

        // Assert
        cut.Markup.ShouldContain($"Summary from {ScannedAt.ToLocalTime():HH:mm}.");
        cut.Markup.ShouldContain("CustomerCreated · Timeout");
    }

    [Fact]
    public void WarnAboutSkippedAutoForwardedMessages()
    {
        // Arrange
        var node = Queue();

        // Act
        var cut = RenderConfirmation(node, 80, autoForwarded: 3);

        // Assert
        cut.Markup.ShouldContain("3 of these messages arrived via auto-forwarding from another entity and will be skipped.");
    }

    [Fact]
    public void NotWarn_WhenNoMessageWasAutoForwarded()
    {
        // Arrange
        var node = Queue();

        // Act
        var cut = RenderConfirmation(node, 80);

        // Assert
        cut.Markup.ShouldNotContain("auto-forwarding");
    }

    private IRenderedComponent<ReplayConfirmationDialog> RenderConfirmation(ResourceTreeNode node, int count, int autoForwarded = 0) =>
        RenderDialog<ReplayConfirmationDialog>(p =>
        {
            p[nameof(ReplayConfirmationDialog.Selection)] = new SummaryRowSelection(
                MessageSummaryService.KeyFor(node, SubQueue.DeadLetter), "CustomerCreated · Timeout",
                Enumerable.Range(1, count).Select(i => (long)i).ToList(), count);
            p[nameof(ReplayConfirmationDialog.ResourceTreeNode)] = node;
            p[nameof(ReplayConfirmationDialog.ScannedAtUtc)] = ScannedAt;
            p[nameof(ReplayConfirmationDialog.AutoForwardedCount)] = autoForwarded;
        });
}
