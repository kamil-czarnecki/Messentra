using System.Globalization;
using Messentra.Features.Explorer.MessageGrid;
using Messentra.Features.Explorer.Messages;

namespace Messentra.Features.Explorer.Summary;

/// <summary>Resolves a grouping field of a message: a broker (system) property or an application property.</summary>
public static class MessageFieldResolver
{
    public static string? Resolve(
        BrokerProperties broker,
        IReadOnlyDictionary<string, object> appProperties,
        SummaryField field) =>
        field.Source == ColumnSource.BrokerProperty
            ? ResolveBroker(broker, field.Name)
            : ResolveApplication(appProperties, field.Name);

    /// <summary>Field names as used by the MCP tools: known broker property names, otherwise an application property.</summary>
    public static string? Resolve(
        BrokerProperties broker,
        IReadOnlyDictionary<string, object> appProperties,
        string fieldName) =>
        Resolve(broker, appProperties, SummaryField.FromTypedName(fieldName));

    private static string? ResolveBroker(BrokerProperties broker, string name) =>
        name.ToLowerInvariant() switch
        {
            "label" or "subject" => broker.Label,
            "deadletterreason" => broker.DeadLetterReason,
            "deadlettererrordescription" => broker.DeadLetterErrorDescription,
            "deadlettersource" => broker.DeadLetterSource,
            "deliverycount" => broker.DeliveryCount.ToString(CultureInfo.InvariantCulture),
            "partitionkey" => broker.PartitionKey,
            "replytosessionid" => broker.ReplyToSessionId,
            "correlationid" => broker.CorrelationId,
            "messageid" => broker.MessageId,
            "contenttype" => broker.ContentType,
            "sessionid" => broker.SessionId,
            "to" => broker.To,
            "replyto" => broker.ReplyTo,
            _ => null
        };

    private static string? ResolveApplication(IReadOnlyDictionary<string, object> appProperties, string name) =>
        appProperties.TryGetValue(name, out var value) && value is not null
            ? Convert.ToString(value, CultureInfo.InvariantCulture)
            : null;
}
