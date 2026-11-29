using Microsoft.AspNetCore.Components.Web;
using Bunit;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Explorer.Messages.FetchQueueMessages;
using Messentra.Features.Explorer.Resources.Components.Details.Tabs.Summary;
using Messentra.Features.Explorer.Summary;
using Moq;
using Shouldly;
using Xunit;

namespace Messentra.ComponentTests.Features.Explorer.Resources.Components.Details.Tabs.Summary;

public sealed class SummaryMessagesDialogShould : SummaryTabTestBase
{
    [Fact]
    public void ListEveryMessageOfTheRow()
    {
        // Arrange
        var node = Queue();
        var selection = Populate(node, [1, 3], Message(1), Message(2), Message(3));

        // Act
        var cut = RenderMessagesDialog(node, selection);

        // Assert
        cut.FindAll("tr.summary-message-row").Select(r => r.QuerySelector("td")!.TextContent.Trim()).ShouldBe(["1", "3"]);
        cut.Markup.ShouldContain("msg-1");
        cut.Markup.ShouldNotContain("msg-2");
    }

    [Fact]
    public async Task ShowBodyFromStore_WithoutPeeking()
    {
        // Arrange
        var node = Queue();
        var selection = Populate(node, [1], Message(1));
        var cut = RenderMessagesDialog(node, selection);

        // Act
        await cut.Find("tr.summary-message-row").ClickAsync();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find(".summary-message-body").TextContent.ShouldContain("seq"));
        MockMediator.Verify(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("Enter")]
    [InlineData(" ")]
    public async Task OpenAMessageFromTheKeyboard(string key)
    {
        // Arrange
        var node = Queue();
        var selection = Populate(node, [1], Message(1));
        var cut = RenderMessagesDialog(node, selection);
        var row = cut.Find("tr.summary-message-row");

        // Act
        await row.KeyDownAsync(new KeyboardEventArgs { Key = key });

        // Assert
        row.GetAttribute("tabindex").ShouldBe("0");
        await cut.WaitForAssertionAsync(() => cut.Find(".summary-message-body").TextContent.ShouldContain("seq"));
    }

    [Fact]
    public async Task ShowNoSettlementActions()
    {
        // Arrange
        var node = Queue();
        var selection = Populate(node, [1], Message(1));

        // Act
        var cut = RenderMessagesDialog(node, selection);
        await cut.Find("tr.summary-message-row").ClickAsync();

        // Assert
        string[] settlementActions = ["Complete", "Abandon", "Dead-letter", "Resend", "Export selected"];
        cut.FindAll("button").Select(b => b.TextContent.Trim()).Intersect(settlementActions).ShouldBeEmpty();
    }

    private SummaryRowSelection Populate(Messentra.Features.Explorer.Resources.ResourceTreeNode node, long[] rowSequences, params ServiceBusMessage[] messages)
    {
        var key = MessageSummaryService.KeyFor(node, SubQueue.DeadLetter);
        Store.Reset(key);
        Store.Append(key, messages);
        return new SummaryRowSelection(key, "CustomerCreated · Timeout", rowSequences, rowSequences.Length);
    }

    private IRenderedComponent<SummaryMessagesDialog> RenderMessagesDialog(
        Messentra.Features.Explorer.Resources.ResourceTreeNode node,
        SummaryRowSelection selection) =>
        RenderDialog<SummaryMessagesDialog>(p =>
        {
            p[nameof(SummaryMessagesDialog.Selection)] = selection;
            p[nameof(SummaryMessagesDialog.ResourceTreeNode)] = node;
        });
}

public sealed class SummaryMessagesDialogWithoutBodiesShould : SummaryTabTestBase
{
    protected override long BodyBudgetBytes => 0;

    [Fact]
    public async Task PeekBody_WhenNotKeptInStore()
    {
        // Arrange
        var node = Queue();
        FetchMessagesOptions? requested = null;
        MockMediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Callback<Mediator.IQuery<IReadOnlyCollection<ServiceBusMessage>>, CancellationToken>((q, _) => requested = ((FetchQueueMessagesQuery)q).Options)
            .Returns(new ValueTask<IReadOnlyCollection<ServiceBusMessage>>([Message(7)]));
        var selection = Populate(node, 7);
        var cut = RenderMessagesDialog(node, selection);

        // Act
        await cut.Find("tr.summary-message-row").ClickAsync();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Find(".summary-message-body").TextContent.ShouldContain("seq"));
        requested.ShouldNotBeNull();
        (requested.Mode, requested.MessageCount, requested.StartSequence, requested.SubQueue)
            .ShouldBe((FetchMode.Peek, 1, (long?)7, SubQueue.DeadLetter));
    }

    [Fact]
    public async Task ShowNoLongerInDeadLetterQueue_WhenPeekReturnsDifferentSequence()
    {
        // Arrange
        var node = Queue();
        MockMediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IReadOnlyCollection<ServiceBusMessage>>([Message(9)]));
        var selection = Populate(node, 7);
        var cut = RenderMessagesDialog(node, selection);

        // Act
        await cut.Find("tr.summary-message-row").ClickAsync();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("no longer in the dead-letter queue"));
    }

    [Fact]
    public async Task ShowError_WhenPeekFails()
    {
        // Arrange
        var node = Queue();
        MockMediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("token expired"));
        var selection = Populate(node, 7);
        var cut = RenderMessagesDialog(node, selection);

        // Act
        await cut.Find("tr.summary-message-row").ClickAsync();

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("Couldn't load this message: token expired"));
    }

    [Fact]
    public async Task ShowNoLongerInQueue_ForActiveMessageThatWasConsumed()
    {
        // Arrange
        var node = Queue();
        MockMediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IReadOnlyCollection<ServiceBusMessage>>([]));
        var key = MessageSummaryService.KeyFor(node, SubQueue.Active);
        Store.Reset(key);
        Store.Append(key, [Message(7)]);
        var cut = RenderMessagesDialog(node, new SummaryRowSelection(key, "row", [7], 1));

        // Act
        await cut.Find("tr.summary-message-row").ClickAsync();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.Markup.ShouldContain("This message is no longer in the queue.");
            cut.Markup.ShouldNotContain("dead-letter");
        });
    }

    private SummaryRowSelection Populate(Messentra.Features.Explorer.Resources.ResourceTreeNode node, long sequence)
    {
        var key = MessageSummaryService.KeyFor(node, SubQueue.DeadLetter);
        Store.Reset(key);
        Store.Append(key, [Message(sequence)]);
        return new SummaryRowSelection(key, "row", [sequence], 1);
    }

    private IRenderedComponent<SummaryMessagesDialog> RenderMessagesDialog(
        Messentra.Features.Explorer.Resources.ResourceTreeNode node,
        SummaryRowSelection selection) =>
        RenderDialog<SummaryMessagesDialog>(p =>
        {
            p[nameof(SummaryMessagesDialog.Selection)] = selection;
            p[nameof(SummaryMessagesDialog.ResourceTreeNode)] = node;
        });
}
