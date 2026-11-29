using Messentra.Features.Explorer.Messages;
using Messentra.Features.Explorer.Summary;

namespace Messentra.UnitTests.Features.Explorer.Summary;

internal static class SummaryTestData
{
    public static BrokerProperties Broker(
        long sequenceNumber = 1,
        string? label = null,
        string? deadLetterReason = null,
        string? deadLetterDescription = null) =>
        new(
            MessageId: $"msg-{sequenceNumber}", SequenceNumber: sequenceNumber,
            CorrelationId: "corr", SessionId: null, ReplyToSessionId: null,
            EnqueuedTimeUtc: DateTime.UtcNow, ScheduledEnqueueTimeUtc: DateTime.UtcNow,
            TimeToLive: TimeSpan.FromDays(1), LockedUntilUtc: DateTime.UtcNow,
            ExpiresAtUtc: DateTime.UtcNow.AddDays(1), DeliveryCount: 1,
            Label: label, To: null, ReplyTo: null, PartitionKey: null, ContentType: "application/json",
            DeadLetterReason: deadLetterReason, DeadLetterErrorDescription: deadLetterDescription);

    public static ScannedMessage Scanned(
        int position,
        object? payloadType = null,
        string? reason = null,
        string? description = null) =>
        new(
            position,
            Broker(position, deadLetterReason: reason, deadLetterDescription: description),
            payloadType is null
                ? new Dictionary<string, object>()
                : new Dictionary<string, object> { ["PayloadTypeId"] = payloadType },
            MessageBody.FromText("{}"));
}

internal static class SummaryNodes
{
    public static readonly Messentra.Domain.ConnectionConfig Config =
        Messentra.Domain.ConnectionConfig.CreateConnectionString("Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v");

    public static Messentra.Features.Explorer.Resources.QueueTreeNode Queue(string name = "orders", bool partitioned = false) =>
        new("NS",
            new Messentra.Infrastructure.AzureServiceBus.Resource.Queue(name, $"https://test/{name}",
                new Messentra.Infrastructure.AzureServiceBus.ResourceOverview("Active", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
                    new Messentra.Infrastructure.AzureServiceBus.MessageInfo(0, 0, 0, 0, 0, 0),
                    new Messentra.Infrastructure.AzureServiceBus.SizeInfo(0, 1024)),
                new Messentra.Infrastructure.AzureServiceBus.QueueProperties(TimeSpan.FromDays(14), TimeSpan.FromSeconds(60), TimeSpan.MaxValue,
                    10, false, null, null, partitioned, false, TimeSpan.FromMinutes(1), false, 256, string.Empty)),
            Config);
}
