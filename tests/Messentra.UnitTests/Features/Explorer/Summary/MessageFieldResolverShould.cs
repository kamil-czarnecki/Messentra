using System.Globalization;
using Messentra.Features.Explorer.MessageGrid;
using Messentra.Features.Explorer.Summary;
using Shouldly;
using Xunit;
using static Messentra.UnitTests.Features.Explorer.Summary.SummaryTestData;

namespace Messentra.UnitTests.Features.Explorer.Summary;

public sealed class MessageFieldResolverShould
{
    [Fact]
    public void ResolveBrokerField()
    {
        // Arrange
        var broker = Broker(label: "Orders");

        // Act
        var value = MessageFieldResolver.Resolve(broker, new Dictionary<string, object>(), new SummaryField(ColumnSource.BrokerProperty, "Label"));

        // Assert
        value.ShouldBe("Orders");
    }

    [Fact]
    public void ResolveEveryBrokerField()
    {
        // Arrange
        var broker = Broker(label: "Orders", deadLetterReason: "MaxDelivery", deadLetterDescription: "Too many") with
        {
            DeadLetterSource = "orders-in", DeliveryCount = 10, PartitionKey = "pk", ReplyToSessionId = "rs"
        };
        string[] names = ["Subject", "DeadLetterReason", "DeadLetterErrorDescription", "DeadLetterSource", "DeliveryCount", "PartitionKey", "ReplyToSessionId"];

        // Act
        var values = names.Select(n => MessageFieldResolver.Resolve(broker, new Dictionary<string, object>(), SummaryField.FromTypedName(n)));

        // Assert
        values.ShouldBe(["Orders", "MaxDelivery", "Too many", "orders-in", "10", "pk", "rs"]);
    }

    [Fact]
    public void ResolveBrokerFieldByMcpName()
    {
        // Arrange
        var broker = Broker() with { DeliveryCount = 7 };

        // Act
        var value = MessageFieldResolver.Resolve(broker, new Dictionary<string, object>(), "DeliveryCount");

        // Assert
        value.ShouldBe("7");
    }

    [Fact]
    public void ResolveApplicationProperty()
    {
        // Arrange
        var app = new Dictionary<string, object> { ["PayloadTypeId"] = "CustomerCreated" };

        // Act
        var value = MessageFieldResolver.Resolve(Broker(), app, new SummaryField(ColumnSource.AppProperty, "PayloadTypeId"));

        // Assert
        value.ShouldBe("CustomerCreated");
    }

    [Fact]
    public void ResolveNonStringApplicationPropertyInvariant()
    {
        // Arrange
        var app = new Dictionary<string, object> { ["int"] = 42, ["double"] = 1.5, ["bool"] = true };
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("pl-PL");

        // Act
        string?[] values;
        try
        {
            values =
            [
                MessageFieldResolver.Resolve(Broker(), app, new SummaryField(ColumnSource.AppProperty, "int")),
                MessageFieldResolver.Resolve(Broker(), app, new SummaryField(ColumnSource.AppProperty, "double")),
                MessageFieldResolver.Resolve(Broker(), app, new SummaryField(ColumnSource.AppProperty, "bool"))
            ];
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }

        // Assert
        values.ShouldBe(["42", "1.5", "True"]);
    }

    [Fact]
    public void ReturnNull_WhenPropertyMissingOrNull()
    {
        // Arrange
        var app = new Dictionary<string, object> { ["empty"] = null! };

        // Act
        var missing = MessageFieldResolver.Resolve(Broker(), app, new SummaryField(ColumnSource.AppProperty, "PayloadTypeId"));
        var nullValue = MessageFieldResolver.Resolve(Broker(), app, new SummaryField(ColumnSource.AppProperty, "empty"));

        // Assert
        missing.ShouldBeNull();
        nullValue.ShouldBeNull();
    }

    [Fact]
    public void ResolveMcpFieldNames()
    {
        // Arrange
        var broker = Broker(label: "Orders", deadLetterReason: "MaxDeliveryCountExceeded");

        // Act
        var subject = MessageFieldResolver.Resolve(broker, new Dictionary<string, object>(), "subject");
        var reason = MessageFieldResolver.Resolve(broker, new Dictionary<string, object>(), "deadLetterReason");

        // Assert
        subject.ShouldBe("Orders");
        reason.ShouldBe("MaxDeliveryCountExceeded");
    }
}
