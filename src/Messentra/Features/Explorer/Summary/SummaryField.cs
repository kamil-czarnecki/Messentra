using Messentra.Features.Explorer.MessageGrid;

namespace Messentra.Features.Explorer.Summary;

public sealed record SummaryField(ColumnSource Source, string Name)
{
    /// <summary>Broker (system) properties a summary can be grouped by.</summary>
    public static readonly IReadOnlyList<SummaryField> BrokerFields =
    [
        new(ColumnSource.BrokerProperty, "Label"),
        new(ColumnSource.BrokerProperty, "CorrelationId"),
        new(ColumnSource.BrokerProperty, "ContentType"),
        new(ColumnSource.BrokerProperty, "SessionId"),
        new(ColumnSource.BrokerProperty, "To"),
        new(ColumnSource.BrokerProperty, "ReplyTo"),
        new(ColumnSource.BrokerProperty, "MessageId"),
        new(ColumnSource.BrokerProperty, "DeadLetterReason"),
        new(ColumnSource.BrokerProperty, "DeadLetterErrorDescription"),
        new(ColumnSource.BrokerProperty, "DeadLetterSource"),
        new(ColumnSource.BrokerProperty, "DeliveryCount"),
        new(ColumnSource.BrokerProperty, "PartitionKey"),
        new(ColumnSource.BrokerProperty, "ReplyToSessionId")
    ];

    /// <summary>
    /// A name typed by the user: a known broker property (case-insensitive; "Subject" is the SDK's name for Label),
    /// otherwise an application property.
    /// </summary>
    public static SummaryField FromTypedName(string name)
    {
        var trimmed = name.Trim();
        var brokerName = string.Equals(trimmed, "Subject", StringComparison.OrdinalIgnoreCase) ? "Label" : trimmed;
        return BrokerFields.FirstOrDefault(f => string.Equals(f.Name, brokerName, StringComparison.OrdinalIgnoreCase))
               ?? new SummaryField(ColumnSource.AppProperty, trimmed);
    }
}
