using Messentra.Features.Explorer.MessageGrid;
using Messentra.Features.Explorer.Summary;
using Shouldly;
using Xunit;

namespace Messentra.UnitTests.Features.Explorer.Summary;

public sealed class SummaryFieldShould
{
    [Theory]
    [InlineData("Subject", "Label")]
    [InlineData("subject", "Label")]
    [InlineData("Label", "Label")]
    [InlineData("deadletterreason", "DeadLetterReason")]
    [InlineData("DeadLetterErrorDescription", "DeadLetterErrorDescription")]
    [InlineData("DeadLetterSource", "DeadLetterSource")]
    [InlineData("DeliveryCount", "DeliveryCount")]
    [InlineData("PartitionKey", "PartitionKey")]
    [InlineData("ReplyToSessionId", "ReplyToSessionId")]
    [InlineData("MessageId", "MessageId")]
    public void RecognizeTypedBrokerPropertyNames(string typed, string expected)
    {
        // Arrange & Act
        var field = SummaryField.FromTypedName(typed);

        // Assert
        field.ShouldBe(new SummaryField(ColumnSource.BrokerProperty, expected));
    }

    [Fact]
    public void TreatOtherNamesAsApplicationProperties()
    {
        // Arrange & Act
        var field = SummaryField.FromTypedName(" PayloadTypeId ");

        // Assert
        field.ShouldBe(new SummaryField(ColumnSource.AppProperty, "PayloadTypeId"));
    }

    [Fact]
    public void OfferEveryGroupableBrokerPropertyAsSuggestion()
    {
        // Arrange & Act
        var names = SummaryField.BrokerFields.Select(f => f.Name);

        // Assert
        names.ShouldBe(
        [
            "Label", "CorrelationId", "ContentType", "SessionId", "To", "ReplyTo", "MessageId", "DeadLetterReason",
            "DeadLetterErrorDescription", "DeadLetterSource", "DeliveryCount", "PartitionKey", "ReplyToSessionId"
        ], ignoreOrder: true);
    }
}
