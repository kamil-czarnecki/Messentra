using Bunit;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Jobs;
using Messentra.Features.Layout.State;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using Shouldly;
using Xunit;

namespace Messentra.ComponentTests.Features.Explorer.Resources.Components.Details.Tabs.Summary;

public sealed class SummaryReplayShould : SummaryTabTestBase
{
    private const string Partitioned = "Replay isn't supported for partitioned queues/topics";

    [Fact]
    public async Task HideReplay_OnActive()
    {
        // Arrange
        SetupPeek(Message(1, "CustomerCreated"));
        var cut = RenderSummaryTab(Queue());
        await SelectView(cut, "Active");

        // Act
        Scan(cut);

        // Assert
        await cut.WaitForAssertionAsync(() => Rows(cut).Count.ShouldBe(1));
        cut.FindAll("button").ShouldNotContain(b => b.TextContent.Trim() == "Replay");
    }

    [Fact]
    public async Task DisableReplay_ForPartitionedQueue()
    {
        // Arrange
        var node = Queue(partitioned: true);
        Populate(node, Message(1, reason: "Timeout"));

        // Act
        var cut = RenderSummaryTab(node);
        await cut.Find("button.summary-expand").ClickAsync();

        // Assert
        ReplayButtons(cut).ShouldAllBe(b => b.HasAttribute("disabled"));
        cut.FindAll($"span[title=\"{Partitioned}\"]").ShouldNotBeEmpty();
    }

    [Fact]
    public void DisableReplay_ForSubscriptionOfPartitionedTopic()
    {
        // Arrange
        SetTopicPartitioning("orders-topic", partitioned: true);
        var node = Subscription();
        Populate(node, Message(1, reason: "Timeout"));

        // Act
        var cut = RenderSummaryTab(node);

        // Assert
        ReplayButtons(cut).ShouldAllBe(b => b.HasAttribute("disabled"));
    }

    [Fact]
    public void EnableReplay_ForSubscriptionOfNonPartitionedTopic()
    {
        // Arrange
        SetTopicPartitioning("orders-topic", partitioned: false);
        var node = Subscription();
        Populate(node, Message(1, reason: "Timeout"));

        // Act
        var cut = RenderSummaryTab(node);

        // Assert
        ReplayButtons(cut).ShouldAllBe(b => !b.HasAttribute("disabled"));
    }

    [Fact]
    public async Task AllowReplay_ForRowsDeeperThan5000()
    {
        // Arrange
        var node = Queue();
        var messages = Enumerable.Range(1, 5_000).Select(i => Message(i, reason: "Other"))
            .Append(Message(5_001, reason: "Timeout")).ToArray();
        Populate(node, messages);

        // Act
        var cut = RenderSummaryTab(node);
        await cut.Find("button.summary-expand").ClickAsync();

        // Assert
        cut.FindAll("tr.summary-error-row").Single(r => r.TextContent.Contains("Timeout"))
            .QuerySelector("button.summary-replay")!.HasAttribute("disabled").ShouldBeFalse();
    }

    [Fact]
    public async Task DispatchReplayAction_WithRowSequenceNumbers_WhenConfirmed()
    {
        // Arrange
        var node = Queue();
        Populate(node, Message(1, reason: "Timeout"), Message(2, reason: "Other"), Message(3, reason: "Timeout"));
        var cut = RenderSummaryTab(node);
        await cut.Find("button.summary-expand").ClickAsync();
        cut.FindAll("tr.summary-error-row").Single(r => r.TextContent.Contains("Timeout")).QuerySelector("button.summary-replay")!.Click();
        await cut.WaitForAssertionAsync(() => MudDialog.Markup.ShouldContain("Replay 2 dead-lettered messages?"));

        // Act
        await MudDialog.FindAll("button").Single(b => b.TextContent.Trim() == "Create replay job").ClickAsync();

        // Assert
        await cut.WaitForAssertionAsync(() => MockDispatcher.Verify(x => x.Dispatch(It.Is<EnqueueReplayMessagesAction>(a =>
            a.Request.SequenceNumbers.SequenceEqual(new long[] { 1, 3 }) &&
            a.Request.Source == new ResourceTarget.Queue("orders", SubQueue.DeadLetter) &&
            a.Request.MaxMessagesToReceive == 104 &&
            a.Request.LockDuration == TimeSpan.FromSeconds(60))), Times.Once));
    }

    [Fact]
    public async Task ReplayTheResourceTheRowCameFrom_WhenTheSelectionChangesWhileConfirming()
    {
        // Arrange
        var node = Queue();
        Populate(node, Message(1, reason: "Timeout"));
        var cut = RenderSummaryTab(node);
        cut.Find("button.summary-replay").Click();
        await cut.WaitForAssertionAsync(() => MudDialog.Markup.ShouldContain("Replay 1 dead-lettered message"));
        cut.Render(p => p.Add(x => x.ResourceTreeNode, Queue("payments")));

        // Act
        await MudDialog.FindAll("button").Single(b => b.TextContent.Trim() == "Create replay job").ClickAsync();

        // Assert
        await cut.WaitForAssertionAsync(() => MockDispatcher.Verify(x => x.Dispatch(It.Is<EnqueueReplayMessagesAction>(a =>
            a.Request.Source == new ResourceTarget.Queue("orders", SubQueue.DeadLetter))), Times.Once));
    }

    [Fact]
    public async Task LogActivityAndShowSnackbar_WhenConfirmed()
    {
        // Arrange
        var node = Queue();
        Populate(node, Message(1, reason: "Timeout"));
        var cut = RenderSummaryTab(node);
        ReplayButtons(cut).First().Click();
        await cut.WaitForAssertionAsync(() => MudDialog.Markup.ShouldContain("Create replay job"));

        // Act
        await MudDialog.FindAll("button").Single(b => b.TextContent.Trim() == "Create replay job").ClickAsync();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            MockDispatcher.Verify(x => x.Dispatch(It.Is<LogActivityAction>(a =>
                a.Log.Level == "Info" && a.Log.Message.Contains("Replay job enqueued for 'orders' (1 messages)"))), Times.Once);
            Services.GetRequiredService<ISnackbar>().ShownSnackbars.ShouldContain(s => s.Message == "Replay job created");
        });
    }

    [Fact]
    public async Task WarnAboutAutoForwardedMessagesOfTheRow_BeforeReplay()
    {
        // Arrange
        var node = Queue();
        Populate(node, Message(1, reason: "Timeout", deadLetterSource: "other-queue"), Message(2, reason: "Timeout"));
        var cut = RenderSummaryTab(node);

        // Act
        ReplayButtons(cut).First().Click();

        // Assert
        await cut.WaitForAssertionAsync(() =>
            MudDialog.Markup.ShouldContain("1 of these messages arrived via auto-forwarding from another entity and will be skipped."));
    }

    [Fact]
    public async Task NotDispatch_WhenCancelled()
    {
        // Arrange
        var node = Queue();
        Populate(node, Message(1, reason: "Timeout"));
        var cut = RenderSummaryTab(node);
        ReplayButtons(cut).First().Click();
        await cut.WaitForAssertionAsync(() => MudDialog.Markup.ShouldContain("Create replay job"));

        // Act
        await MudDialog.FindAll("button").Single(b => b.TextContent.Trim() == "Cancel").ClickAsync();

        // Assert
        MockDispatcher.Verify(x => x.Dispatch(It.IsAny<EnqueueReplayMessagesAction>()), Times.Never);
    }

    private static IReadOnlyList<AngleSharp.Dom.IElement> ReplayButtons(IRenderedComponent<Messentra.Features.Explorer.Resources.Components.Details.Tabs.Summary.SummaryTab> cut) =>
        cut.FindAll("button.summary-replay");
}
