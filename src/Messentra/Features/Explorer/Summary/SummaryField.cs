using Messentra.Features.Explorer.MessageGrid;

namespace Messentra.Features.Explorer.Summary;

public sealed record SummaryField(ColumnSource Source, string Name)
{
    public static readonly IReadOnlyList<SummaryField> BrokerFields =
    [
        new(ColumnSource.BrokerProperty, "Label"),
        new(ColumnSource.BrokerProperty, "CorrelationId"),
        new(ColumnSource.BrokerProperty, "ContentType"),
        new(ColumnSource.BrokerProperty, "SessionId"),
        new(ColumnSource.BrokerProperty, "To"),
        new(ColumnSource.BrokerProperty, "ReplyTo"),
        new(ColumnSource.BrokerProperty, "MessageId")
    ];
}
