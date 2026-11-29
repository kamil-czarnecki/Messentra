using Messentra.Features.Explorer.Messages;

namespace Messentra.Features.Mcp.PeekMessages;

public sealed record PeekedMessage(
    string? MessageId,
    long SequenceNumber,
    string? Subject,
    string? ContentType,
    string? CorrelationId,
    DateTime EnqueuedAtUtc,
    DateTime ExpiresAtUtc,
    int DeliveryCount,
    string? DeadLetterReason,
    string? DeadLetterErrorDescription,
    string Body,
    BodyType BodyType,
    IReadOnlyDictionary<string, string> ApplicationProperties)
{
    internal static PeekedMessage From(ServiceBusMessage message)
    {
        var broker = message.Message.BrokerProperties;

        return new PeekedMessage(
            broker.MessageId,
            broker.SequenceNumber,
            broker.Label,
            broker.ContentType,
            broker.CorrelationId,
            broker.EnqueuedTimeUtc,
            broker.ExpiresAtUtc,
            broker.DeliveryCount,
            broker.DeadLetterReason,
            broker.DeadLetterErrorDescription,
            message.Message.Body.Text,
            message.Message.Body.Type,
            message.Message.ApplicationProperties
                .ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToString() ?? string.Empty));
    }
}
