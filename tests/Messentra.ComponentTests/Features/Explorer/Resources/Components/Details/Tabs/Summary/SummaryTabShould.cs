using Microsoft.Extensions.DependencyInjection;
using Bunit;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Explorer.Messages.FetchQueueMessages;
using Moq;
using Shouldly;
using Xunit;

namespace Messentra.ComponentTests.Features.Explorer.Resources.Components.Details.Tabs.Summary;

public sealed class SummaryTabShould : SummaryTabTestBase
{
    [Fact]
    public void ShowEmptyState_BeforeScan()
    {
        // Arrange
        var node = Queue();

        // Act
        var cut = RenderSummaryTab(node);

        // Assert
        cut.Markup.ShouldContain("No messages scanned");
        cut.FindAll("tr.summary-row").ShouldBeEmpty();
    }

    [Fact]
    public async Task GroupByATypedBrokerProperty()
    {
        // Arrange
        SetupPeek(Message(1), Message(2), Message(3));
        var cut = RenderSummaryTab(Queue());
        await SelectView(cut, "Active");
        await AddField(cut, "DeliveryCount");

        // Act
        Scan(cut);

        // Assert
        await cut.WaitForAssertionAsync(() => Rows(cut).ShouldBe([("10", "3")]));
    }

    [Fact]
    public async Task ShowCountsPerPayloadType_AfterScanningActive()
    {
        // Arrange
        SetupPeek(Message(1, "CustomerCreated"), Message(2, "CustomerCreated"), Message(3, "CustomerCreated"), Message(4, "OrderPlaced"));
        var cut = RenderSummaryTab(Queue());
        await SelectView(cut, "Active");
        await AddField(cut, "PayloadTypeId");

        // Act
        Scan(cut);

        // Assert
        await cut.WaitForAssertionAsync(() => Rows(cut).ShouldBe([("CustomerCreated", "3"), ("OrderPlaced", "1")]));
        cut.FindAll("tr.summary-row")[0].QuerySelector(".summary-percent")!.TextContent.Trim().ShouldBe("75%");
        cut.FindAll("tr.summary-error-row").ShouldBeEmpty();
    }

    [Fact]
    public async Task ShowNotSetRow_ForMessagesWithoutProperty()
    {
        // Arrange
        SetupPeek(Message(1, "CustomerCreated"), Message(2));
        var cut = RenderSummaryTab(Queue());
        await SelectView(cut, "Active");
        await AddField(cut, "PayloadTypeId");

        // Act
        Scan(cut);

        // Assert
        await cut.WaitForAssertionAsync(() => Rows(cut).ShouldContain(("(not set)", "1")));
    }

    [Fact]
    public async Task BreakDownDeadLetterGroupsByReasonAndDescription()
    {
        // Arrange
        SetupPeek(
            Message(1, "CustomerCreated", "NullReference", "Object reference not set"),
            Message(2, "CustomerCreated", "NullReference", "Object reference not set"),
            Message(3, "CustomerCreated", "Timeout", "CRM timeout"));
        var cut = RenderSummaryTab(Queue());
        await AddField(cut, "PayloadTypeId");
        Scan(cut);
        await cut.WaitForAssertionAsync(() => Rows(cut).ShouldBe([("CustomerCreated", "3")]));
        await WaitForScanToFinishAsync(cut);

        // Act
        await cut.Find("tr.summary-row button.summary-expand").ClickAsync();

        // Assert
        var errorRows = cut.FindAll("tr.summary-error-row")
            .Select(r => (r.QuerySelector(".summary-error")!.TextContent.Trim(), r.QuerySelector(".summary-count")!.TextContent.Trim()))
            .ToList();
        errorRows.ShouldBe([("NullReference · \"Object reference not set\"", "2"), ("Timeout · \"CRM timeout\"", "1")]);
    }

    [Fact]
    public async Task LabelTheReasonToggleAndReportWhetherItIsExpanded()
    {
        // Arrange
        var node = Queue();
        Populate(node, Message(1, reason: "Timeout"));
        var cut = RenderSummaryTab(node);
        cut.Find("button.summary-expand").GetAttribute("aria-expanded").ShouldBe("false");

        // Act
        await cut.Find("button.summary-expand").ClickAsync();

        // Assert
        var toggle = cut.Find("button.summary-expand");
        toggle.GetAttribute("aria-label").ShouldBe("Show dead-letter reasons for All messages");
        toggle.GetAttribute("aria-expanded").ShouldBe("true");
    }

    [Fact]
    public async Task OpenReadOnlyMessages_FromDeadLetterErrorRow()
    {
        // Arrange
        SetupPeek(Message(1, "CustomerCreated", "Timeout", "CRM timeout"));
        var cut = RenderSummaryTab(Queue());
        Scan(cut);
        await cut.WaitForAssertionAsync(() => Rows(cut).Count.ShouldBe(1));
        await WaitForScanToFinishAsync(cut);
        await cut.Find("tr.summary-row button.summary-expand").ClickAsync();

        // Act
        await cut.FindAll("tr.summary-error-row button").Single(b => b.TextContent.Trim() == "Show messages").ClickAsync();

        // Assert
        await cut.WaitForAssertionAsync(() => MudDialog.FindAll("tr.summary-message-row").Count.ShouldBe(1));
    }

    [Fact]
    public async Task OfferShowMessages_OnActive()
    {
        // Arrange
        SetupPeek(Message(1, "CustomerCreated"));
        var cut = RenderSummaryTab(Queue());
        await SelectView(cut, "Active");

        // Act
        Scan(cut);

        // Assert
        await cut.WaitForAssertionAsync(() => Rows(cut).Count.ShouldBe(1));
        cut.FindAll("tr.summary-row button").ShouldContain(b => b.TextContent.Trim() == "Show messages");
    }

    [Fact]
    public async Task ShowStoredSummary_WhenTabIsRenderedAgain()
    {
        // Arrange
        SetupPeek(Message(1, "CustomerCreated"), Message(2, "OrderPlaced"));
        var node = Queue();
        var first = RenderSummaryTab(node);
        await AddField(first, "PayloadTypeId");
        Scan(first);
        await first.WaitForAssertionAsync(() => Rows(first).Count.ShouldBe(2));
        await DisposeComponentsAsync();
        MockMediator.Invocations.Clear();

        // Act
        var second = RenderSummaryTab(node);

        // Assert
        Rows(second).ShouldBe([("CustomerCreated", "1"), ("OrderPlaced", "1")]);
        MockMediator.Verify(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StopListeningForChanges_WhenDisposed()
    {
        // Arrange
        var service = Services.GetRequiredService<Messentra.Features.Explorer.Summary.MessageSummaryService>();
        RenderSummaryTab(Queue());
        var listenersWhileRendered = (Store.ListenerCount, service.ListenerCount);

        // Act
        await DisposeComponentsAsync();

        // Assert
        listenersWhileRendered.ShouldBe((1, 1));
        (Store.ListenerCount, service.ListenerCount).ShouldBe((0, 0));
    }

    [Fact]
    public void HintThatGroupByAcceptsBrokerOrApplicationProperties()
    {
        // Arrange
        var node = Queue();

        // Act
        var cut = RenderSummaryTab(node);

        // Assert
        cut.Find("div.summary-field-input input").GetAttribute("placeholder").ShouldBe("Broker or application property");
    }

    [Fact]
    public void NotOfferQuickPickScanCounts()
    {
        // Arrange
        var node = Queue();

        // Act
        var cut = RenderSummaryTab(node);

        // Assert
        string[] quickPicks = ["100", "1,000", "1.000", "5,000", "5.000"];
        cut.FindAll("button").Select(b => b.TextContent.Trim()).Intersect(quickPicks).ShouldBeEmpty();
    }

    [Fact]
    public async Task OfferRescan_AfterMessagesWereScanned()
    {
        // Arrange
        SetupPeek(Message(1), Message(2));
        var cut = RenderSummaryTab(Queue());

        // Act
        Scan(cut);

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.FindAll("button").ShouldContain(b => b.TextContent.Trim() == "Rescan");
            cut.FindAll("button").ShouldNotContain(b => b.TextContent.Trim() == "Scan");
        });
    }

    [Fact]
    public async Task ShowScanStatusLine()
    {
        // Arrange
        SetupPeek(Message(1), Message(2), Message(3));
        var cut = RenderSummaryTab(Queue(deadLetter: 40));

        // Act
        Scan(cut);

        // Assert
        await cut.WaitForAssertionAsync(() =>
            cut.Find(".summary-status").TextContent.ShouldStartWith("Scanned 3 of 40 messages"));
    }
}

public sealed class SummaryTabAtRecordCapShould : SummaryTabTestBase
{
    protected override int RecordCap => 2;

    [Fact]
    public async Task DisableScanNext_AtRecordCap()
    {
        // Arrange
        SetupPeek(Message(1), Message(2), Message(3));
        var cut = RenderSummaryTab(Queue());

        // Act
        Scan(cut);

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.Markup.ShouldContain("Scan limit of 2 messages reached");
            cut.FindAll("button").Single(x => x.TextContent.Trim().StartsWith("Scan next")).HasAttribute("disabled").ShouldBeTrue();
        });
    }
}
