using Messentra.Features.Layout.State;
using ServiceBusException = Azure.Messaging.ServiceBus.ServiceBusException;
using ServiceBusFailureReason = Azure.Messaging.ServiceBus.ServiceBusFailureReason;
using Bunit;
using Mediator;
using Messentra.Domain;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Explorer.Messages.FetchQueueMessages;
using Messentra.Features.Explorer.Messages.SendMessage;
using Messentra.Features.Explorer.Resources;
using Messentra.Features.Explorer.Resources.Components.Details.Tabs;
using Messentra.Features.Jobs;
using Messentra.Features.Jobs.ExportSelectedMessages;
using Messentra.Features.Settings.UserSettings.GetUserSettings;
using Messentra.Infrastructure.AzureServiceBus;
using Microsoft.AspNetCore.Components;
using Moq;
using Shouldly;
using System.Text.RegularExpressions;
using Xunit;

namespace Messentra.ComponentTests.Features.Explorer.Resources.Components.Details.Tabs.Messages;

public sealed class MessageGridShould : ComponentTestBase
{
    public MessageGridShould()
    {
        MockMediator
            .Setup(x => x.Send(It.IsAny<GetUserSettingsQuery>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.FromResult(new UserSettingsDto(IsDarkMode: false, IsMcpEnabled: false, DefaultMessageCount: 100)));
    }

    private static QueueTreeNode BuildQueueNode(string connectionName = "TestNS", string queueName = "my-queue")
    {
        var overview = new ResourceOverview(
            "Active",
            DateTimeOffset.Now,
            DateTimeOffset.Now,
            new MessageInfo(0, 0, 0, 0, 0, 0),
            new SizeInfo(0, 1024));
        var props = new QueueProperties(
            TimeSpan.FromDays(14), TimeSpan.FromMinutes(5), TimeSpan.MaxValue,
            10, false, null, null, false, false, TimeSpan.Zero, false, null, "");
        var queue = new Resource.Queue(queueName, $"sb://test/queues/{queueName}", overview, props);
        var connectionConfig = ConnectionConfig.CreateEntraId("test.servicebus.windows.net", "tenant", "client");
        return new QueueTreeNode(connectionName, queue, connectionConfig);
    }

    private static ServiceBusMessage BuildServiceBusMessage(
        Mock<IServiceBusMessageContext>? contextMock = null,
        string messageId = "msg-1",
        long sequenceNumber = 1,
        MessageBody? body = null)
    {
        var brokerProperties = new BrokerProperties(
            MessageId: messageId,
            SequenceNumber: sequenceNumber,
            CorrelationId: null, SessionId: null, ReplyToSessionId: null,
            EnqueuedTimeUtc: DateTime.UtcNow, ScheduledEnqueueTimeUtc: DateTime.UtcNow,
            TimeToLive: TimeSpan.FromDays(1),
            LockedUntilUtc: DateTime.UtcNow.AddMinutes(5),
            ExpiresAtUtc: DateTime.UtcNow.AddDays(1),
            DeliveryCount: 1,
            Label: null, To: null, ReplyTo: null, PartitionKey: null, ContentType: null,
            DeadLetterReason: null, DeadLetterErrorDescription: null);
        var dto = new MessageDto(body ?? MessageBody.FromText("Hello"), brokerProperties, new Dictionary<string, object>());
        return new ServiceBusMessage(dto, contextMock?.Object ?? new Mock<IServiceBusMessageContext>().Object);
    }

    private IRenderedComponent<MessageGrid> RenderMessageGrid(ResourceTreeNode node, SubQueue subQueue = SubQueue.Active) =>
        Render<MessageGrid>(p => p
            .Add(x => x.ResourceTreeNode, node)
            .Add(x => x.SubQueue, subQueue)
            .Add(x => x.OnRefresh, EventCallback.Empty));

    private void SetupFetchResponse(params ServiceBusMessage[] messages)
    {
        MockMediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.FromResult<IReadOnlyCollection<ServiceBusMessage>>(messages));
    }

    private static Task SetResourceNode(IRenderedComponent<MessageGrid> cut, ResourceTreeNode node)
    {
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(MessageGrid.ResourceTreeNode)] = node,
            [nameof(MessageGrid.SubQueue)] = SubQueue.Active,
            [nameof(MessageGrid.OnRefresh)] = EventCallback.Empty
        });

        return cut.InvokeAsync(() => cut.Instance.SetParametersAsync(parameters));
    }

    private IRenderedComponent<MessageGrid> RenderMessageGridWithRefreshCounter(
        ResourceTreeNode node, Action onRefresh, SubQueue subQueue = SubQueue.Active) =>
        Render<MessageGrid>(p => p
            .Add(x => x.ResourceTreeNode, node)
            .Add(x => x.SubQueue, subQueue)
            .Add(x => x.OnRefresh, EventCallback.Factory.Create(this, onRefresh)));

    private Task SetResourceNodeWithRefreshCounter(
        IRenderedComponent<MessageGrid> cut, ResourceTreeNode node, Action onRefresh, SubQueue subQueue = SubQueue.Active)
    {
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(MessageGrid.ResourceTreeNode)] = node,
            [nameof(MessageGrid.SubQueue)] = subQueue,
            [nameof(MessageGrid.OnRefresh)] = EventCallback.Factory.Create(this, onRefresh)
        });

        return cut.InvokeAsync(() => cut.Instance.SetParametersAsync(parameters));
    }

    private static AngleSharp.Dom.IElement FindFetchButton(IRenderedComponent<MessageGrid> cut) =>
        cut.FindAll("button").First(x => x.TextContent.Trim() == "Fetch");

    private async Task StartFetchThroughUi(IRenderedComponent<MessageGrid> cut, FetchReceiveMode receiveMode)
    {
        var sentFetches = CountSentFetchQueries();
        FindFetchButton(cut).Click();
        await cut.WaitForAssertionAsync(() =>
            MudDialog.FindAll(".mud-toggle-item").Count.ShouldBeGreaterThan(0));
        await MudDialog.FindAll(".mud-toggle-item").Last().ClickAsync();

        var radios = MudDialog.FindAll("input[type='radio']");
        await (receiveMode == FetchReceiveMode.ReceiveAndDelete ? radios.Last() : radios.First()).ClickAsync();

        await MudDialog.FindAll("button").First(x => x.TextContent.Trim() == "Fetch").ClickAsync();
        await cut.WaitForAssertionAsync(() => CountSentFetchQueries().ShouldBe(sentFetches + 1));
    }

    private int CountSentFetchQueries() =>
        MockMediator.Invocations.Count(x => x.Arguments.FirstOrDefault() is FetchQueueMessagesQuery);

    private async Task FetchMessagesThroughUi(IRenderedComponent<MessageGrid> cut, FetchMode mode = FetchMode.Peek)
    {
        // ClickAsync causes deadlock 
        cut.FindAll("button").First(x => x.TextContent.Trim() == "Fetch").Click();

        await cut.WaitForAssertionAsync(() =>
            MudDialog.FindAll("button").Any(x => x.TextContent.Trim() == "Fetch").ShouldBeTrue());

        if (mode == FetchMode.Receive)
        {
            await cut.WaitForAssertionAsync(() =>
                MudDialog.FindAll(".mud-toggle-item").Count.ShouldBeGreaterThan(0));
            await MudDialog.FindAll(".mud-toggle-item").Last().ClickAsync();
        }

        await MudDialog.FindAll("button").First(x => x.TextContent.Trim() == "Fetch").ClickAsync();
        await cut.InvokeAsync(() => Task.CompletedTask);
    }

    private static void SelectFirstMessageInGrid(IRenderedComponent<MessageGrid> cut)
    {
        cut.WaitForAssertion(() =>
            cut.FindAll("tbody .mud-checkbox input[type='checkbox']").Count.ShouldBeGreaterThan(0));
        cut.FindAll("tbody .mud-checkbox input[type='checkbox']").First().Change(true);
    }

    private static async Task SelectAllMessagesInGrid(IRenderedComponent<MessageGrid> cut, int expectedCount)
    {
        await cut.WaitForAssertionAsync(() =>
            cut.FindAll("tbody .mud-checkbox input[type='checkbox']").Count.ShouldBe(expectedCount));
        for (var i = 0; i < expectedCount; i++)
            cut.FindAll("tbody .mud-checkbox input[type='checkbox']")[i].Change(true);
    }

    private string[] ReadProgressCounters() =>
        MudDialog.FindAll(".mud-typography-h5").Select(x => x.TextContent.Trim()).ToArray();

    private static bool HasSelectedCountLabel(IRenderedComponent<MessageGrid> cut)
    {
        return cut.FindAll(".mud-typography")
            .Select(x => x.TextContent.Trim())
            .Any(x => Regex.IsMatch(x, @"^\d+\s+selected$", RegexOptions.IgnoreCase));
    }

    [Fact]
    public async Task RetainMessagesWhenSameResourceNodeIsRefreshed()
    {
        // Arrange
        var node = BuildQueueNode();
        var message = BuildServiceBusMessage(messageId: "same-node-msg");
        SetupFetchResponse(message);
        var cut = RenderMessageGrid(node);

        // Act
        await FetchMessagesThroughUi(cut);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("same-node-msg"));
        var refreshedNode = node with { IsLoading = false };
        await SetResourceNode(cut, refreshedNode);

        // Assert
        cut.Markup.ShouldContain("same-node-msg");
    }

    [Fact]
    public async Task ClearMessagesWhenNavigatingToDifferentResource()
    {
        // Arrange
        var node = BuildQueueNode(queueName: "queue-a");
        var message = BuildServiceBusMessage(messageId: "other-resource-msg");
        SetupFetchResponse(message);
        var cut = RenderMessageGrid(node);

        // Act
        await FetchMessagesThroughUi(cut);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("other-resource-msg"));
        var differentNode = BuildQueueNode(queueName: "queue-b");
        await SetResourceNode(cut, differentNode);

        // Assert
        cut.Markup.ShouldNotContain("other-resource-msg");
    }

    [Fact]
    public async Task NotShowMessagesInNewResourceWhenNavigatingDuringReceiveAndDeleteFetch()
    {
        // Arrange
        var pendingFetch = new TaskCompletionSource<IReadOnlyCollection<ServiceBusMessage>>();
        MockMediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(pendingFetch.Task));
        var cut = RenderMessageGrid(BuildQueueNode(queueName: "queue-a"));

        // Act
        cut.FindAll("button").First(x => x.TextContent.Trim() == "Fetch").Click();
        await cut.WaitForAssertionAsync(() =>
            MudDialog.FindAll(".mud-toggle-item").Count.ShouldBeGreaterThan(0));
        await MudDialog.FindAll(".mud-toggle-item").Last().ClickAsync();
        await MudDialog.FindAll("input[type='radio']").Last().ClickAsync();
        await MudDialog.FindAll("button").First(x => x.TextContent.Trim() == "Fetch").ClickAsync();
        await cut.WaitForAssertionAsync(() =>
            MockMediator.Verify(x => x.Send(
                It.Is<FetchQueueMessagesQuery>(q => q.Options.ReceiveMode == FetchReceiveMode.ReceiveAndDelete),
                It.IsAny<CancellationToken>()), Times.Once));

        await SetResourceNode(cut, BuildQueueNode(queueName: "queue-b"));
        await cut.InvokeAsync(() => pendingFetch.SetResult([BuildServiceBusMessage(messageId: "late-msg")]));

        // Assert
        await cut.WaitForAssertionAsync(() =>
            MockDispatcher.Verify(x => x.Dispatch(It.Is<LogActivityAction>(a =>
                a.Log.Level == "Warning" &&
                a.Log.Message.Contains("queue-a") &&
                a.Log.Message.Contains("1 message(s)"))), Times.Once));
        cut.Markup.ShouldNotContain("late-msg");
    }

    [Fact]
    public async Task LogDiscardedMessagesUnderOriginatingConnectionWhenNavigatingToAnotherConnection()
    {
        // Arrange
        var pendingFetch = new TaskCompletionSource<IReadOnlyCollection<ServiceBusMessage>>();
        MockMediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(pendingFetch.Task));
        var cut = RenderMessageGrid(BuildQueueNode(connectionName: "NS-1", queueName: "queue-a"));

        // Act
        await StartFetchThroughUi(cut, FetchReceiveMode.ReceiveAndDelete);
        await SetResourceNode(cut, BuildQueueNode(connectionName: "NS-2", queueName: "queue-b"));
        await cut.InvokeAsync(() => pendingFetch.SetResult([BuildServiceBusMessage(messageId: "late-msg")]));

        // Assert
        await cut.WaitForAssertionAsync(() =>
            MockDispatcher.Verify(x => x.Dispatch(It.Is<LogActivityAction>(a =>
                a.Log.Connection == "NS-1" &&
                a.Log.Level == "Warning" &&
                a.Log.Message.Contains("were discarded"))), Times.Once));
        MockDispatcher.Verify(x => x.Dispatch(It.Is<LogActivityAction>(a =>
            a.Log.Connection == "NS-2" && a.Log.Message.Contains("queue-a"))), Times.Never);
    }

    [Fact]
    public async Task KeepNewResourceFetchInProgressWhenCanceledFetchFinishesAfterNavigation()
    {
        // Arrange
        var fetchA = new TaskCompletionSource<IReadOnlyCollection<ServiceBusMessage>>();
        var fetchB = new TaskCompletionSource<IReadOnlyCollection<ServiceBusMessage>>();
        MockMediator
            .SetupSequence(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(fetchA.Task))
            .Returns(new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(fetchB.Task));
        var refreshCount = 0;
        var cut = RenderMessageGridWithRefreshCounter(BuildQueueNode(queueName: "queue-a"), () => refreshCount++);

        // Act
        await StartFetchThroughUi(cut, FetchReceiveMode.ReceiveAndDelete);
        await SetResourceNodeWithRefreshCounter(cut, BuildQueueNode(queueName: "queue-b"), () => refreshCount++);
        await StartFetchThroughUi(cut, FetchReceiveMode.PeekLock);
        await cut.InvokeAsync(() => fetchA.SetResult([BuildServiceBusMessage(messageId: "late-msg")]));

        // Assert
        FindFetchButton(cut).HasAttribute("disabled").ShouldBeTrue();
        cut.Find(".mud-table-loading").ShouldNotBeNull();
        refreshCount.ShouldBe(0);
    }

    [Fact]
    public async Task KeepNewResourceFetchModeWhenCanceledFetchFinishesLast()
    {
        // Arrange
        var fetchA = new TaskCompletionSource<IReadOnlyCollection<ServiceBusMessage>>();
        var fetchB = new TaskCompletionSource<IReadOnlyCollection<ServiceBusMessage>>();
        MockMediator
            .SetupSequence(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(fetchA.Task))
            .Returns(new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(fetchB.Task));
        MockMediator
            .Setup(x => x.Send(It.IsAny<SendMessagesCommand>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.FromResult(new SendMessagesResult(
                TotalCount: 1,
                SentCount: 1,
                SentSequenceNumbers: new HashSet<long> { 1 },
                Errors: [])));
        var peekLockContext = new Mock<IServiceBusMessageContext>();
        peekLockContext.Setup(x => x.Complete(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var refreshCount = 0;
        var cut = RenderMessageGridWithRefreshCounter(BuildQueueNode(queueName: "queue-a"), () => refreshCount++, SubQueue.DeadLetter);

        // Act
        await StartFetchThroughUi(cut, FetchReceiveMode.ReceiveAndDelete);
        await SetResourceNodeWithRefreshCounter(cut, BuildQueueNode(queueName: "queue-b"), () => refreshCount++, SubQueue.DeadLetter);
        await StartFetchThroughUi(cut, FetchReceiveMode.PeekLock);
        await cut.InvokeAsync(() => fetchB.SetResult([BuildServiceBusMessage(peekLockContext, "peek-lock-msg")]));
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("peek-lock-msg"));
        await cut.InvokeAsync(() => fetchA.SetResult([BuildServiceBusMessage(messageId: "late-msg")]));
        SelectFirstMessageInGrid(cut);
        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Resend").Click();
        await MudDialog.Find("button:contains('Resend All')").ClickAsync();

        // Assert
        await MudDialog.WaitForAssertionAsync(() =>
            peekLockContext.Verify(x => x.Complete(It.IsAny<CancellationToken>()), Times.Once));
        cut.Markup.ShouldNotContain("late-msg");
        refreshCount.ShouldBe(0);
    }

    [Fact]
    public async Task ShowBinaryBodyAsHexInMessageDetails()
    {
        // Arrange
        var binary = MessageBody.FromBytes(BinaryData.FromBytes(new byte[] { 0xFF, 0xFE, 0x00, 0x80, 0x1F, 0x8B }));
        SetupFetchResponse(BuildServiceBusMessage(messageId: "binary-msg", body: binary));
        var cut = RenderMessageGrid(BuildQueueNode());

        // Act
        await FetchMessagesThroughUi(cut);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("binary-msg"));
        SelectFirstMessageInGrid(cut);

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.Markup.ShouldContain("Binary body (6 bytes), not UTF-8 text, shown as hex");
            cut.Find("pre.binary-body").TextContent.ShouldBe("FF FE 00 80 1F 8B");
        });
    }

    [Fact]
    public async Task ClearMessagesWhenNavigatingToDifferentConnection()
    {
        // Arrange
        var node = BuildQueueNode(connectionName: "NS-1");
        var message = BuildServiceBusMessage(messageId: "other-connection-msg");
        SetupFetchResponse(message);
        var cut = RenderMessageGrid(node);

        // Act
        await FetchMessagesThroughUi(cut);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("other-connection-msg"));
        var differentConnection = BuildQueueNode(connectionName: "NS-2");
        await SetResourceNode(cut, differentConnection);

        // Assert
        cut.Markup.ShouldNotContain("other-connection-msg");
    }

    [Fact]
    public async Task ResendWithAutoCompleteSendsCommandAndCompletesSelectedMessage()
    {
        // Arrange
        var contextMock = new Mock<IServiceBusMessageContext>();
        contextMock.Setup(x => x.Complete(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var message = BuildServiceBusMessage(contextMock, "auto-complete-msg");
        SetupFetchResponse(message);

        MockMediator
            .Setup(x => x.Send(It.IsAny<SendMessagesCommand>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.FromResult(new SendMessagesResult(
                TotalCount: 1,
                SentCount: 1,
                SentSequenceNumbers: new HashSet<long> { 1 },
                Errors: [])));

        var cut = RenderMessageGrid(BuildQueueNode(), SubQueue.DeadLetter);

        // Act
        await FetchMessagesThroughUi(cut, FetchMode.Receive);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("auto-complete-msg"));
        SelectFirstMessageInGrid(cut);
        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Resend").Click();

        // Confirm resend in the dialog
        await MudDialog.Find("button:contains('Resend All')").ClickAsync();

        // Assert
        await MudDialog.WaitForAssertionAsync(() =>
        {
            MockMediator.Verify(x => x.Send(It.IsAny<SendMessagesCommand>(), It.IsAny<CancellationToken>()), Times.Once);
            contextMock.Verify(x => x.Complete(It.IsAny<CancellationToken>()), Times.Once);
        });
    }

    [Fact]
    public async Task ResendWithAutoCompleteLogsWarningWhenCompletingOriginalMessageFails()
    {
        // Arrange
        var contextMock = new Mock<IServiceBusMessageContext>();
        contextMock
            .Setup(x => x.Complete(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("The lock supplied is invalid.", ServiceBusFailureReason.MessageLockLost));
        var message = BuildServiceBusMessage(contextMock, "lock-lost-msg");
        SetupFetchResponse(message);

        MockMediator
            .Setup(x => x.Send(It.IsAny<SendMessagesCommand>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.FromResult(new SendMessagesResult(
                TotalCount: 1,
                SentCount: 1,
                SentSequenceNumbers: new HashSet<long> { 1 },
                Errors: [])));

        var cut = RenderMessageGrid(BuildQueueNode(), SubQueue.DeadLetter);

        // Act
        await FetchMessagesThroughUi(cut, FetchMode.Receive);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("lock-lost-msg"));
        SelectFirstMessageInGrid(cut);
        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Resend").Click();
        await MudDialog.Find("button:contains('Resend All')").ClickAsync();

        // Assert
        await MudDialog.WaitForAssertionAsync(() =>
        {
            contextMock.Verify(x => x.Complete(It.IsAny<CancellationToken>()), Times.Once);
            MockDispatcher.Verify(
                x => x.Dispatch(It.Is<LogActivityAction>(a =>
                    a.Log.Level == "Warning" &&
                    a.Log.Message.Contains("Resent 0/1") &&
                    a.Log.Message.Contains("Failed: 1"))),
                Times.Once);
            MockDispatcher.Verify(
                x => x.Dispatch(It.Is<LogActivityAction>(a =>
                    a.Log.Level == "Info" && a.Log.Message.StartsWith("Resent"))),
                Times.Never);
        });
    }

    [Fact]
    public async Task ResendWithAutoCompleteReportsBothSendAndCompleteFailuresInSameChunk()
    {
        // Arrange
        var notSentContext = new Mock<IServiceBusMessageContext>();
        var lockLostContext = new Mock<IServiceBusMessageContext>();
        lockLostContext
            .Setup(x => x.Complete(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("lock-expired-original", ServiceBusFailureReason.MessageLockLost));
        SetupFetchResponse(
            BuildServiceBusMessage(notSentContext, "oversized-msg", sequenceNumber: 1),
            BuildServiceBusMessage(lockLostContext, "lock-lost-msg", sequenceNumber: 2));

        MockMediator
            .Setup(x => x.Send(It.IsAny<SendMessagesCommand>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.FromResult(new SendMessagesResult(
                TotalCount: 2,
                SentCount: 1,
                SentSequenceNumbers: new HashSet<long> { 2 },
                Errors: [new SendMessagesError(1, "message-too-large")])));

        var cut = RenderMessageGrid(BuildQueueNode(), SubQueue.DeadLetter);

        // Act
        await FetchMessagesThroughUi(cut, FetchMode.Receive);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("lock-lost-msg"));
        await SelectAllMessagesInGrid(cut, 2);
        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Resend").Click();
        await MudDialog.Find("button:contains('Resend All')").ClickAsync();

        // Assert
        await MudDialog.WaitForAssertionAsync(() =>
        {
            MudDialog.Markup.ShouldContain("message-too-large");
            MudDialog.Markup.ShouldContain("lock-expired-original");
        });
    }

    [Fact]
    public async Task ResendWithAutoCompleteReportsEveryFailedCompleteInSameChunk()
    {
        // Arrange
        var firstContext = new Mock<IServiceBusMessageContext>();
        firstContext
            .Setup(x => x.Complete(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("first-lock-expired", ServiceBusFailureReason.MessageLockLost));
        var secondContext = new Mock<IServiceBusMessageContext>();
        secondContext
            .Setup(x => x.Complete(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("second-lock-expired", ServiceBusFailureReason.MessageLockLost));
        SetupFetchResponse(
            BuildServiceBusMessage(firstContext, "first-msg", sequenceNumber: 1),
            BuildServiceBusMessage(secondContext, "second-msg", sequenceNumber: 2));

        MockMediator
            .Setup(x => x.Send(It.IsAny<SendMessagesCommand>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.FromResult(new SendMessagesResult(
                TotalCount: 2,
                SentCount: 2,
                SentSequenceNumbers: new HashSet<long> { 1, 2 },
                Errors: [])));

        var cut = RenderMessageGrid(BuildQueueNode(), SubQueue.DeadLetter);

        // Act
        await FetchMessagesThroughUi(cut, FetchMode.Receive);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("second-msg"));
        await SelectAllMessagesInGrid(cut, 2);
        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Resend").Click();
        await MudDialog.Find("button:contains('Resend All')").ClickAsync();

        // Assert
        await MudDialog.WaitForAssertionAsync(() =>
        {
            MudDialog.Markup.ShouldContain("first-lock-expired");
            MudDialog.Markup.ShouldContain("second-lock-expired");
        });
    }

    [Fact]
    public async Task ResendWithAutoCompleteReportsConsistentCountsWhenCompletesFailConcurrently()
    {
        // Arrange
        const int messageCount = 100;
        // 100 failures each report progress and re-render the dialog, which can exceed bUnit's 1s default on CI
        var resendTimeout = TimeSpan.FromSeconds(10);
        var startedCompletes = 0;
        var allCompletesStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messages = Enumerable.Range(1, messageCount).Select(i =>
        {
            var context = new Mock<IServiceBusMessageContext>();
            context
                .Setup(x => x.Complete(It.IsAny<CancellationToken>()))
                .Returns(async () =>
                {
                    if (Interlocked.Increment(ref startedCompletes) == messageCount)
                        allCompletesStarted.SetResult();
                    await allCompletesStarted.Task;
                    throw new ServiceBusException("lock-expired", ServiceBusFailureReason.MessageLockLost);
                });
            return BuildServiceBusMessage(context, $"concurrent-msg-{i}", sequenceNumber: i);
        }).ToArray();
        SetupFetchResponse(messages);

        MockMediator
            .Setup(x => x.Send(It.IsAny<SendMessagesCommand>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.FromResult(new SendMessagesResult(
                TotalCount: messageCount,
                SentCount: messageCount,
                SentSequenceNumbers: Enumerable.Range(1, messageCount).Select(i => (long)i).ToHashSet(),
                Errors: [])));

        var cut = RenderMessageGrid(BuildQueueNode(), SubQueue.DeadLetter);

        // Act
        await FetchMessagesThroughUi(cut, FetchMode.Receive);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("concurrent-msg-1"));
        cut.Find("thead .mud-checkbox input[type='checkbox']").Change(true);
        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Resend").Click();
        await MudDialog.Find("button:contains('Resend All')").ClickAsync();

        // Assert
        await MudDialog.WaitForAssertionAsync(() =>
            MockDispatcher.Verify(x => x.Dispatch(It.Is<LogActivityAction>(a =>
                a.Log.Message.Contains($"Resent 0/{messageCount}"))), Times.Once), resendTimeout);
        await MudDialog.WaitForAssertionAsync(() =>
        {
            MudDialog.FindAll(".mud-typography-h5").Select(x => x.TextContent.Trim())
                .ShouldBe(["0", messageCount.ToString(), "0"]);
            MudDialog.Markup.ShouldContain($"+ {Math.Min(messageCount, 50) - 3} more");
        }, resendTimeout);
    }

    [Fact]
    public async Task ResendWithAutoCompleteKeepsMessagesPendingUntilOriginalsAreCompleted()
    {
        // Arrange
        var startedCompletes = 0;
        var bothCompletesStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCompletes = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ServiceBusMessage BuildGatedMessage(string messageId, long sequenceNumber)
        {
            var context = new Mock<IServiceBusMessageContext>();
            context
                .Setup(x => x.Complete(It.IsAny<CancellationToken>()))
                .Returns(async () =>
                {
                    if (Interlocked.Increment(ref startedCompletes) == 2)
                        bothCompletesStarted.SetResult();
                    await releaseCompletes.Task;
                });
            return BuildServiceBusMessage(context, messageId, sequenceNumber);
        }
        SetupFetchResponse(BuildGatedMessage("gated-1", 1), BuildGatedMessage("gated-2", 2));

        MockMediator
            .Setup(x => x.Send(It.IsAny<SendMessagesCommand>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.FromResult(new SendMessagesResult(
                TotalCount: 2,
                SentCount: 2,
                SentSequenceNumbers: new HashSet<long> { 1, 2 },
                Errors: [])));

        var cut = RenderMessageGrid(BuildQueueNode(), SubQueue.DeadLetter);

        // Act
        await FetchMessagesThroughUi(cut, FetchMode.Receive);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("gated-2"));
        await SelectAllMessagesInGrid(cut, 2);
        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Resend").Click();
        await MudDialog.Find("button:contains('Resend All')").ClickAsync();
        // Completes start on the thread pool while nothing re-renders, so wait for the signal, not for a render
        await bothCompletesStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await MudDialog.InvokeAsync(() => { });
        await MudDialog.InvokeAsync(() => { });
        var countersWhileCompleting = ReadProgressCounters();

        releaseCompletes.SetResult();

        // Assert
        countersWhileCompleting.ShouldBe(["0", "0", "2"]);
        await MudDialog.WaitForAssertionAsync(() => ReadProgressCounters().ShouldBe(["2", "0", "0"]));
    }

    [Fact]
    public async Task ResendWithoutAutoCompleteSendsCommandButDoesNotCompleteSelectedMessage()
    {
        // Arrange
        var contextMock = new Mock<IServiceBusMessageContext>();
        contextMock.Setup(x => x.Complete(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var message = BuildServiceBusMessage(contextMock, "no-auto-complete-msg");
        SetupFetchResponse(message);

        MockMediator
            .Setup(x => x.Send(It.IsAny<SendMessagesCommand>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.FromResult(new SendMessagesResult(
                TotalCount: 1,
                SentCount: 1,
                SentSequenceNumbers: new HashSet<long> { 1 },
                Errors: [])));

        var cut = RenderMessageGrid(BuildQueueNode(), SubQueue.DeadLetter);

        // Act
        await FetchMessagesThroughUi(cut);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("no-auto-complete-msg"));
        SelectFirstMessageInGrid(cut);
        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Resend").Click();

        // Confirm resend in the dialog
        await MudDialog.Find("button:contains('Resend All')").ClickAsync();

        // Assert
        await MudDialog.WaitForAssertionAsync(() =>
        {
            MockMediator.Verify(x => x.Send(It.IsAny<SendMessagesCommand>(), It.IsAny<CancellationToken>()), Times.Once);
            contextMock.Verify(x => x.Complete(It.IsAny<CancellationToken>()), Times.Never);
        });
    }

    [Fact]
    public async Task ResendWithAutoCompleteOnlyCompletesSuccessfullyResentMessages()
    {
        // Arrange
        var firstContext = new Mock<IServiceBusMessageContext>();
        firstContext.Setup(x => x.Complete(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var secondContext = new Mock<IServiceBusMessageContext>();
        secondContext.Setup(x => x.Complete(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var firstMessage = BuildServiceBusMessage(firstContext, "partial-1", sequenceNumber: 1);
        var secondMessage = BuildServiceBusMessage(secondContext, "partial-2", sequenceNumber: 2);
        SetupFetchResponse(firstMessage, secondMessage);

        MockMediator
            .Setup(x => x.Send(It.IsAny<SendMessagesCommand>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.FromResult(new SendMessagesResult(
                TotalCount: 2,
                SentCount: 1,
                SentSequenceNumbers: new HashSet<long> { 2 },
                Errors: [new SendMessagesError(1, "oversized")])));

        var cut = RenderMessageGrid(BuildQueueNode(), SubQueue.DeadLetter);

        // Act
        await FetchMessagesThroughUi(cut, FetchMode.Receive);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("partial-1"));
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("partial-2"));

        var checkboxes = cut.FindAll("tbody .mud-checkbox input[type='checkbox']");
        checkboxes[0].Change(true);
        checkboxes[1].Change(true);

        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Resend").Click();
        await MudDialog.Find("button:contains('Resend All')").ClickAsync();

        // Assert
        await MudDialog.WaitForAssertionAsync(() =>
        {
            MockMediator.Verify(x => x.Send(It.IsAny<SendMessagesCommand>(), It.IsAny<CancellationToken>()), Times.Once);
            firstContext.Verify(x => x.Complete(It.IsAny<CancellationToken>()), Times.Never);
            secondContext.Verify(x => x.Complete(It.IsAny<CancellationToken>()), Times.Once);
        });
    }

    [Fact]
    public async Task EnqueueExportSelectedMessagesJobWhenExportConfirmed()
    {
        // Arrange
        var message = BuildServiceBusMessage(messageId: "export-msg-1", sequenceNumber: 1);
        SetupFetchResponse(message);

        var cut = RenderMessageGrid(BuildQueueNode());

        // Act — fetch, select, click Export selected, confirm dialog
        await FetchMessagesThroughUi(cut);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("export-msg-1"));
        SelectFirstMessageInGrid(cut);

        cut.FindAll("button").Single(x => x.TextContent.Trim().StartsWith("Export selected")).Click();

        await MudDialog.Find("button.mud-button-text-primary").ClickAsync();

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            MockDispatcher.Verify(
                x => x.Dispatch(It.Is<EnqueueExportSelectedMessagesAction>(a =>
                    a.Request.ResourceLabel == "my-queue-Active" &&
                    a.Request.Messages.Count == 1)),
                Times.Once);
        });
    }

    [Fact]
    public async Task NotShowSelectedCountLabelWhenNoItemsSelected()
    {
        // Arrange
        var message = BuildServiceBusMessage(messageId: "no-selection-msg", sequenceNumber: 1);
        SetupFetchResponse(message);
        var cut = RenderMessageGrid(BuildQueueNode());

        // Act
        await FetchMessagesThroughUi(cut);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("no-selection-msg"));

        // Assert
        HasSelectedCountLabel(cut).ShouldBeFalse();
    }

    [Fact]
    public async Task ShowCorrectCountInSelectedCountLabel()
    {
        // Arrange
        var message = BuildServiceBusMessage(messageId: "count-test-msg", sequenceNumber: 1);
        SetupFetchResponse(message);
        var cut = RenderMessageGrid(BuildQueueNode());

        // Act
        await FetchMessagesThroughUi(cut);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("count-test-msg"));
        SelectFirstMessageInGrid(cut);

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("1 selected"));
    }

    [Fact]
    public async Task KeepSelectedCountLabelVisibleWhenFilterHidesSelectedMessage()
    {
        // Arrange
        var selectedMessage = BuildServiceBusMessage(messageId: "hidden-after-filter", sequenceNumber: 1);
        var otherMessage = BuildServiceBusMessage(messageId: "show-only-this", sequenceNumber: 2);
        SetupFetchResponse(selectedMessage, otherMessage);
        var cut = RenderMessageGrid(BuildQueueNode());

        // Act
        await FetchMessagesThroughUi(cut);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("hidden-after-filter"));
        SelectFirstMessageInGrid(cut);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("1 selected"));

        cut.Find("input[placeholder='Search']").Input("show-only-this");

        // Assert
        await cut.WaitForAssertionAsync(() =>
        {
            cut.Markup.ShouldNotContain("hidden-after-filter");
            cut.Markup.ShouldContain("1 selected");
        });
    }

    [Fact]
    public async Task HideSelectedCountLabelAfterDeselectingAllItems()
    {
        // Arrange
        var message = BuildServiceBusMessage(messageId: "deselect-me-msg", sequenceNumber: 1);
        SetupFetchResponse(message);
        var cut = RenderMessageGrid(BuildQueueNode());

        // Act
        await FetchMessagesThroughUi(cut);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("deselect-me-msg"));
        SelectFirstMessageInGrid(cut);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("1 selected"));

        cut.Find("tbody .mud-checkbox input[type='checkbox']").Change(false);

        // Assert
        await cut.WaitForAssertionAsync(() => HasSelectedCountLabel(cut).ShouldBeFalse());
    }

    [Fact]
    public async Task ClearSearchFilterAfterFetch()
    {
        // Arrange
        var firstMessage = BuildServiceBusMessage(messageId: "visible-after-refetch", sequenceNumber: 1);
        var secondMessage = BuildServiceBusMessage(messageId: "filter-target", sequenceNumber: 2);
        var fetchCount = 0;

        MockMediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                fetchCount++;
                return ValueTask.FromResult<IReadOnlyCollection<ServiceBusMessage>>([firstMessage, secondMessage]);
            });

        var cut = RenderMessageGrid(BuildQueueNode());

        // Act
        await FetchMessagesThroughUi(cut);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("visible-after-refetch"));
        cut.Find("input[placeholder='Search']").Input("filter-target");
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldNotContain("visible-after-refetch"));

        await FetchMessagesThroughUi(cut);

        // Assert
        fetchCount.ShouldBe(2);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("visible-after-refetch"));
        await cut.WaitForAssertionAsync(() =>
            (cut.Find("input[placeholder='Search']").GetAttribute("value") ?? string.Empty).ShouldBe(string.Empty));
    }

    [Fact]
    public async Task KeepSelectedMessageExpandedAfterFilterHideAndClear()
    {
        // Arrange
        var selectedMessage = BuildServiceBusMessage(messageId: "expand-me", sequenceNumber: 1);
        var otherMessage = BuildServiceBusMessage(messageId: "other-item", sequenceNumber: 2);
        SetupFetchResponse(selectedMessage, otherMessage);
        var cut = RenderMessageGrid(BuildQueueNode());

        // Act
        await FetchMessagesThroughUi(cut);
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("expand-me"));
        SelectFirstMessageInGrid(cut);
        await cut.WaitForAssertionAsync(() => cut.FindAll(".message-tabs").Count.ShouldBe(1));

        cut.Find("input[placeholder='Search']").Input("other-item");
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldNotContain("expand-me"));

        cut.Find("input[placeholder='Search']").Input(string.Empty);

        // Assert
        await cut.WaitForAssertionAsync(() => cut.Markup.ShouldContain("expand-me"));
        await cut.WaitForAssertionAsync(() => cut.FindAll(".message-tabs").Count.ShouldBe(1));
    }
}
