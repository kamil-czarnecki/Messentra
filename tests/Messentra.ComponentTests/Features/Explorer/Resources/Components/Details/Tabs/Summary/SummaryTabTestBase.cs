using Shouldly;
using Bunit;
using Messentra.Domain;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Explorer.Messages.FetchQueueMessages;
using Messentra.Features.Explorer.Resources;
using Messentra.Features.Explorer.Resources.Components.Details.Tabs.Summary;
using Messentra.Features.Explorer.Summary;
using Messentra.Infrastructure.AzureServiceBus;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Messentra.ComponentTests.Features.Explorer.Resources.Components.Details.Tabs.Summary;

public abstract class SummaryTabTestBase : ComponentTestBase
{
    protected virtual int RecordCap => 50_000;

    protected MessageSummaryStore Store => Services.GetRequiredService<MessageSummaryStore>();

    protected virtual long BodyBudgetBytes => 200L * 1024 * 1024;

    protected override MessageSummaryStore CreateSummaryStore() => new(bodyBudgetBytes: BodyBudgetBytes, recordCap: RecordCap);

    protected static QueueTreeNode Queue(string name = "orders", long active = 10, long deadLetter = 5, bool partitioned = false)
    {
        var overview = new ResourceOverview("Active", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            new MessageInfo(active, deadLetter, 0, 0, 0, active + deadLetter), new SizeInfo(0, 1024));
        var properties = new QueueProperties(TimeSpan.FromDays(14), TimeSpan.FromSeconds(60), TimeSpan.MaxValue,
            10, false, null, null, partitioned, false, TimeSpan.FromMinutes(1), false, 256, string.Empty);
        return new QueueTreeNode("NS", new Resource.Queue(name, $"sb://test/{name}", overview, properties),
            ConnectionConfig.CreateConnectionString("Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v"));
    }

    protected static readonly ConnectionConfig TestConfig =
        ConnectionConfig.CreateConnectionString("Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v");

    protected static SubscriptionTreeNode Subscription(string topic = "orders-topic", string name = "billing")
    {
        var overview = new ResourceOverview("Active", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            new MessageInfo(0, 5, 0, 0, 0, 5), new SizeInfo(0, 1024));
        var properties = new SubscriptionProperties(TimeSpan.FromDays(14), TimeSpan.FromSeconds(60), TimeSpan.MaxValue,
            10, false, null, null, false, string.Empty);
        return new SubscriptionTreeNode("NS", new Resource.Subscription(name, topic, $"sb://test/{topic}/{name}", overview, properties), TestConfig);
    }

    protected void SetTopicPartitioning(string topic, bool partitioned)
    {
        var overview = new ResourceOverview("Active", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            new MessageInfo(0, 0, 0, 0, 0, 0), new SizeInfo(0, 1024));
        var topicNode = new TopicTreeNode("NS",
            new Resource.Topic(topic, $"sb://test/{topic}", overview,
                new TopicProperties(TimeSpan.FromDays(14), TimeSpan.MaxValue, partitioned, false, TimeSpan.FromMinutes(1), 256, string.Empty), []),
            TestConfig);
        var ns = new NamespaceEntry(1, "NS", TestConfig, false, [],
            new Dictionary<string, TopicEntry> { [topic] = new(topicNode, false, []) }, []);
        GetState<ResourceState>().SetState(new ResourceState([ns], null, []));
    }

    protected void Populate(ResourceTreeNode node, params ServiceBusMessage[] messages)
    {
        var key = MessageSummaryService.KeyFor(node, SubQueue.DeadLetter);
        Store.Reset(key);
        Store.Append(key, messages);
    }

    protected static ServiceBusMessage Message(long sequenceNumber, string? payloadType = null, string? reason = null, string? description = null, string? deadLetterSource = null)
    {
        var broker = new BrokerProperties(
            MessageId: $"msg-{sequenceNumber}", SequenceNumber: sequenceNumber,
            CorrelationId: null, SessionId: null, ReplyToSessionId: null,
            EnqueuedTimeUtc: DateTime.UtcNow, ScheduledEnqueueTimeUtc: DateTime.UtcNow,
            TimeToLive: TimeSpan.FromDays(1), LockedUntilUtc: DateTime.UtcNow, ExpiresAtUtc: DateTime.UtcNow.AddDays(1),
            DeliveryCount: 10, Label: null, To: null, ReplyTo: null, PartitionKey: null, ContentType: "application/json",
            DeadLetterReason: reason, DeadLetterErrorDescription: description, DeadLetterSource: deadLetterSource);
        var app = payloadType is null
            ? new Dictionary<string, object>()
            : new Dictionary<string, object> { ["PayloadTypeId"] = payloadType };
        return new ServiceBusMessage(new MessageDto(MessageBody.FromText($"{{\"seq\":{sequenceNumber}}}"), broker, app),
            new Mock<IServiceBusMessageContext>().Object);
    }

    protected void SetupPeek(params ServiceBusMessage[] messages)
    {
        var served = false;
        MockMediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                var page = served ? [] : (IReadOnlyCollection<ServiceBusMessage>)messages;
                served = true;
                return new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(page);
            });
    }

    protected IRenderedComponent<SummaryTab> RenderSummaryTab(ResourceTreeNode node) =>
        Render<SummaryTab>(p => p.Add(x => x.ResourceTreeNode, node));

    protected static async Task SelectView(IRenderedComponent<SummaryTab> cut, string view) =>
        await cut.FindAll(".mud-toggle-item").Single(x => x.TextContent.Trim() == view).ClickAsync();

    protected static async Task AddField(IRenderedComponent<SummaryTab> cut, string field)
    {
        await cut.Find("div.summary-field-input input").InputAsync(field);
        await cut.FindAll("button").Single(x => x.TextContent.Trim() == "Add").ClickAsync();
    }

    protected static void Scan(IRenderedComponent<SummaryTab> cut) =>
        cut.FindAll("button").Single(x => x.TextContent.Trim() == "Scan").Click();

    // The scan runs in the background and re-renders the tab when it ends; interact only after that, or a found
    // element can be replaced before it's clicked
    protected static Task WaitForScanToFinishAsync(IRenderedComponent<SummaryTab> cut) =>
        cut.WaitForAssertionAsync(() => cut.FindAll("button").ShouldNotContain(x => x.TextContent.Trim() == "Cancel"));

    protected static IReadOnlyList<(string Group, string Count)> Rows(IRenderedComponent<SummaryTab> cut) =>
        cut.FindAll("tr.summary-row")
            .Select(r => (r.QuerySelector(".summary-group")!.TextContent.Trim(), r.QuerySelector(".summary-count")!.TextContent.Trim()))
            .ToList();
}
