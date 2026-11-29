using Microsoft.Extensions.DependencyInjection;
using Bunit;
using Mediator;
using Messentra.Domain;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Explorer.Resources;
using Messentra.Features.Explorer.Resources.Components.Details;
using Messentra.Features.Jobs;
using Messentra.Features.Jobs.ExportMessages;
using Messentra.Features.Layout.State;
using Messentra.Infrastructure.AzureServiceBus;
using Moq;
using Shouldly;
using Xunit;

namespace Messentra.ComponentTests.Features.Explorer.Resources.Components.Details;

public sealed class ResourceDetailsShould : ComponentTestBase
{
    private static QueueTreeNode BuildQueueNode(string name = "my-queue", string status = "Active")
    {
        var overview = new ResourceOverview(
            status,
            DateTimeOffset.Now,
            DateTimeOffset.Now,
            new MessageInfo(10, 2, 0, 0, 0, 12),
            new SizeInfo(1024, 1024));
        var props = new QueueProperties(
            TimeSpan.FromDays(14),
            TimeSpan.FromMinutes(5),
            TimeSpan.MaxValue,
            10,
            false,
            null,
            null,
            false,
            false,
            TimeSpan.Zero,
            false,
            null,
            "");
        var queue = new Resource.Queue(name, $"sb://test/queues/{name}", overview, props);
        var connectionConfig = ConnectionConfig.CreateEntraId("test.servicebus.windows.net", "tenant", "client");
        return new QueueTreeNode("TestNS", queue, connectionConfig);
    }

    private static TopicTreeNode BuildTopicNode(string name = "my-topic", string status = "Active")
    {
        var overview = new ResourceOverview(
            status,
            DateTimeOffset.Now,
            DateTimeOffset.Now,
            new MessageInfo(0, 0, 0, 0, 0, 0),
            new SizeInfo(1024, 1024));
        var props = new TopicProperties(
            TimeSpan.FromDays(14),
            TimeSpan.MaxValue,
            false,
            false,
            TimeSpan.Zero,
            null,
            string.Empty);
        var topic = new Resource.Topic(name, $"sb://test/topics/{name}", overview, props, []);
        var connectionConfig = ConnectionConfig.CreateEntraId("test.servicebus.windows.net", "tenant", "client");
        return new TopicTreeNode("TestNS", topic, connectionConfig);
    }

    [Fact]
    public void NotShowSummaryTab_ForANodeThatIsNotAQueueOrSubscription()
    {
        // Arrange
        var queue = BuildQueueNode();
        var namespaceNode = new NamespaceTreeNode("conn", queue.ConnectionConfig);

        // Act
        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, namespaceNode));

        // Assert
        cut.FindAll(".mud-tab").ShouldNotContain(x => x.TextContent.Contains("Summary"));
    }

    [Fact]
    public void MarkSummaryTabAsExperimental()
    {
        // Arrange
        var node = BuildQueueNode();

        // Act
        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, node));

        // Assert
        var summaryTab = cut.FindAll(".mud-tab").Single(x => x.TextContent.Contains("Summary"));
        var header = summaryTab.QuerySelector(".summary-tab-header")!;
        header.TextContent.Trim().ShouldStartWith("Summary");
        var icon = header.QuerySelector(".summary-experimental-icon")!;
        icon.QuerySelector("title")!.TextContent.ShouldBe("Experimental");
        icon.ClassList.ShouldContain("mud-warning-text");
    }

    [Fact]
    public void DropSummariesOfPreviouslySelectedResource_WhenAnotherResourceIsSelected()
    {
        // Arrange
        var store = Services.GetRequiredService<Messentra.Features.Explorer.Summary.MessageSummaryStore>();
        var previous = BuildQueueNode("previous-queue");
        var previousKey = Messentra.Features.Explorer.Summary.MessageSummaryService.KeyFor(previous, SubQueue.DeadLetter);
        store.Reset(previousKey);

        // Act
        Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, BuildQueueNode("selected-queue")));

        // Assert
        store.Get(previousKey).ShouldBeNull();
    }

    [Fact]
    public void ShowWelcomeMessageWhenNoResourceSelected()
    {
        // Arrange & Act
        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, null));

        // Assert
        cut.Markup.ShouldContain("Welcome to Messentra");
    }

    [Fact]
    public void ShowResourceNameWhenResourceIsSelected()
    {
        // Arrange
        var node = BuildQueueNode();
        
        // Act
        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, node));

        // Assert
        cut.Markup.ShouldContain("my-queue");
    }

    [Fact]
    public void RenderCopyButtonWhenQueueIsSelected()
    {
        // Arrange
        var node = BuildQueueNode();

        // Act
        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, node));

        // Assert
        cut.Find("button[title='Copy resource name']").ShouldNotBeNull();
    }

    [Fact]
    public async Task CopyResourceNameToClipboard_WhenCopyButtonIsClicked()
    {
        // Arrange
        var node = BuildQueueNode();
        var copyCall = JSInterop.SetupVoid("navigator.clipboard.writeText", invocation =>
            invocation.Arguments.Count == 1 &&
            invocation.Arguments[0]?.ToString() == "my-queue");
        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, node));

        // Act
        await cut.Find("button[title='Copy resource name']").ClickAsync();

        // Assert
        copyCall.Invocations.Count.ShouldBe(1);
    }

    [Fact]
    public void ShowActiveStatusChipForActiveQueue()
    {
        // Arrange
        var node = BuildQueueNode(status: "Active");
        
        // Act
        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, node));

        // Assert
        cut.Markup.ShouldContain("Active");
    }

    [Fact]
    public void DispatchRefreshQueueActionOnRefreshClick()
    {
        // Arrange
        var node = BuildQueueNode();
        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, node));

        // Act
        cut.Find("button[title='Refresh']").Click();

        // Assert
        MockDispatcher.Verify(x => x.Dispatch(It.IsAny<RefreshQueueAction>()), Times.Once);
    }

    [Fact]
    public void KeepExportDisabled_WhenOverviewTabIsActive()
    {
        // Arrange
        var node = BuildQueueNode();

        // Act
        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, node));

        // Assert
        cut.Find("button[title='Export all']").HasAttribute("disabled").ShouldBeTrue();
    }

    [Fact]
    public void KeepImportDisabled_WhenOverviewTabIsActive()
    {
        // Arrange
        var node = BuildQueueNode();

        // Act
        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, node));

        // Assert
        cut.Find("button[title='Import']").HasAttribute("disabled").ShouldBeTrue();
    }

    [Fact]
    public async Task EnableExport_WhenMessagesTabIsActive()
    {
        // Arrange
        var node = BuildQueueNode();
        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, node));

        // Act
        await cut.Find(".mud-tab:contains('Messages')").ClickAsync();

        // Assert
        cut.Find("button[title='Export all']").HasAttribute("disabled").ShouldBeFalse();
    }

    [Fact]
    public async Task EnableImport_WhenMessagesTabIsActive()
    {
        // Arrange
        var node = BuildQueueNode();
        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, node));

        // Act
        await cut.Find(".mud-tab:contains('Messages')").ClickAsync();

        // Assert
        cut.Find("button[title='Import']").HasAttribute("disabled").ShouldBeFalse();
    }

    [Fact]
    public async Task KeepImportDisabled_WhenDeadLetterTabIsActive()
    {
        // Arrange
        var node = BuildQueueNode();
        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, node));

        // Act
        await cut.Find(".mud-tab:contains('Dead-letter')").ClickAsync();

        // Assert
        cut.Find("button[title='Import']").HasAttribute("disabled").ShouldBeTrue();
    }

    [Fact]
    public void HideMessagesAndDeadLetterTabs_WhenTopicIsSelected()
    {
        // Arrange
        var node = BuildTopicNode();

        // Act
        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, node));

        // Assert
        cut.FindAll(".mud-tab").Any(x => x.TextContent.Contains("Messages")).ShouldBeFalse();
        cut.FindAll(".mud-tab").Any(x => x.TextContent.Contains("Dead-letter")).ShouldBeFalse();
    }

    [Fact]
    public void ShowMessagesAndDeadLetterTabs_WhenQueueIsSelected()
    {
        // Arrange
        var node = BuildQueueNode();

        // Act
        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, node));

        // Assert
        cut.FindAll(".mud-tab").Any(x => x.TextContent.Contains("Messages")).ShouldBeTrue();
        cut.FindAll(".mud-tab").Any(x => x.TextContent.Contains("Dead-letter")).ShouldBeTrue();
    }

    [Fact]
    public async Task EnqueueDlqExportAndLogActivity_WhenExportConfirmedFromDeadLetterTab()
    {
        // Arrange
        var node = BuildQueueNode();

        var cut = Render<ResourceDetails>(p => p.Add(x => x.SelectedResource, node));
        await cut.Find(".mud-tab:contains('Dead-letter')").ClickAsync();

        // Act
        cut.Find("button[title='Export all']").Click();
        await MudDialog.Find("button:contains('Export')").ClickAsync();

        // Assert
        MockDispatcher.Verify(
            x => x.Dispatch(It.Is<EnqueueExportMessagesAction>(a => IsDeadLetterQueueExport(a))),
            Times.Once);
        MockDispatcher.Verify(
            x => x.Dispatch(It.Is<LogActivityAction>(a =>
                a.Log.Connection == "TestNS" &&
                a.Log.Level == "Info" &&
                a.Log.Message.Contains("Export job enqueued"))),
            Times.Once);

    }

    private static bool IsDeadLetterQueueExport(EnqueueExportMessagesAction action)
    {
        if (action.Request.Target is not ResourceTarget.Queue queueTarget)
            return false;

        return queueTarget.QueueName == "my-queue" &&
               queueTarget.SubQueue == SubQueue.DeadLetter &&
               action.Request.TotalNumberOfMessagesToFetch == 2;
    }
}
