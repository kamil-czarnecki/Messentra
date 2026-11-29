using System.Text.Json;
using System.Text.Json.Serialization;
using Messentra.Features.Explorer.Messages;
using MessageBodyType = Messentra.Features.Explorer.Messages.BodyType;

namespace Messentra.Features.Jobs.Stages;

public sealed record ServiceBusMessageDto(
    object Message,
    ServiceBusProperties Properties,
    IReadOnlyDictionary<string, object> ApplicationProperties,
    // Only written for binary bodies (Message then holds the bytes as base64); absent means a text body,
    // so text exports are unchanged and files exported before this field existed still import as text
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] BodyType? BodyType = null)
{
    public static ServiceBusMessageDto From(MessageDto message) =>
        new(
            GetBody(message),
            new ServiceBusProperties(
                message.BrokerProperties.ContentType,
                message.BrokerProperties.CorrelationId,
                message.BrokerProperties.Label,
                message.BrokerProperties.MessageId,
                message.BrokerProperties.To,
                message.BrokerProperties.ReplyTo,
                message.BrokerProperties.TimeToLive,
                message.BrokerProperties.ReplyToSessionId,
                message.BrokerProperties.SessionId,
                message.BrokerProperties.PartitionKey,
                message.BrokerProperties.ScheduledEnqueueTimeUtc,
                null,
                message.BrokerProperties.EnqueuedTimeUtc
            ),
            message.ApplicationProperties,
            message.Body.Type == MessageBodyType.Binary ? MessageBodyType.Binary : null);

    private static object GetBody(MessageDto message)
    {
        if (message.Body.Type == MessageBodyType.Binary)
            return message.Body.ToBase64();

        var text = message.Body.Text;

        if (message.BrokerProperties.ContentType != "application/json")
            return text;

        try
        {
            return JsonDocument.Parse(text).RootElement;
        }
        catch (JsonException)
        {
            return text;
        }
    }
}
    
public sealed record ServiceBusProperties(
    string? ContentType,
    string? CorrelationId,
    string? Subject,
    string? MessageId,
    string? To,
    string? ReplyTo,
    TimeSpan? TimeToLive,
    string? ReplyToSessionId,
    string? SessionId,
    string? PartitionKey,
    DateTimeOffset? ScheduledEnqueueTime,
    string? TransactionPartitionKey,
    DateTimeOffset? EnqueuedTimeUtc);