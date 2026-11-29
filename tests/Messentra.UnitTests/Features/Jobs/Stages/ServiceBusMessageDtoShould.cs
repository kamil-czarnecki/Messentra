using System.Text.Json;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Jobs.Stages;
using Shouldly;
using Xunit;

namespace Messentra.UnitTests.Features.Jobs.Stages;

public sealed class ServiceBusMessageDtoShould
{
    [Fact]
    public void ParseJsonBody_WhenContentTypeIsApplicationJsonAndPayloadIsValid()
    {
        // Arrange
        var message = new MessageDto(
            Body: MessageBody.FromText("{\"key\":\"value\"}"),
            BrokerProperties: CreateBrokerProperties("application/json"),
            ApplicationProperties: new Dictionary<string, object>());

        // Act
        var result = ServiceBusMessageDto.From(message);

        // Assert
        result.Message.ShouldBeOfType<JsonElement>();
        ((JsonElement)result.Message).GetProperty("key").GetString().ShouldBe("value");
    }

    [Fact]
    public void ReturnRawBody_WhenContentTypeIsApplicationJsonButPayloadIsMalformed()
    {
        // Arrange
        var message = new MessageDto(
            Body: MessageBody.FromText("{ invalid-json"),
            BrokerProperties: CreateBrokerProperties("application/json"),
            ApplicationProperties: new Dictionary<string, object>());

        // Act
        var result = ServiceBusMessageDto.From(message);

        // Assert
        result.Message.ShouldBe("{ invalid-json");
    }

    [Fact]
    public void StoreBinaryBodyAsBase64WithBinaryBodyType()
    {
        // Arrange
        var message = new MessageDto(
            Body: MessageBody.FromBytes(BinaryData.FromBytes(new byte[] { 0xFF, 0xFE, 0x00, 0x80, 0x1F, 0x8B })),
            BrokerProperties: CreateBrokerProperties("application/json"),
            ApplicationProperties: new Dictionary<string, object>());

        // Act
        var result = ServiceBusMessageDto.From(message);

        // Assert
        result.BodyType.ShouldBe(BodyType.Binary);
        result.Message.ShouldBe("//4AgB+L");
    }

    [Fact]
    public void NotWriteBodyType_WhenBodyIsText()
    {
        // Arrange
        var message = new MessageDto(
            Body: MessageBody.FromText("plain"),
            BrokerProperties: CreateBrokerProperties("text/plain"),
            ApplicationProperties: new Dictionary<string, object>());

        // Act
        var json = JsonSerializer.Serialize(
            ServiceBusMessageDto.From(message),
            Messentra.Infrastructure.Database.JsonSerializerOptions.Default);

        // Assert
        json.ShouldNotContain("bodyType");
    }

    [Fact]
    public void ReadExportWithoutBodyTypeAsText()
    {
        // Arrange
        const string exportedBeforeBodyType = """
            { "message": "hello", "properties": { "contentType": "text/plain" }, "applicationProperties": {} }
            """;

        // Act
        var result = JsonSerializer.Deserialize<ServiceBusMessageDto>(
            exportedBeforeBodyType,
            Messentra.Infrastructure.Database.JsonSerializerOptions.Default)!;

        // Assert
        result.BodyType.ShouldBeNull();
        ((JsonElement)result.Message).GetString().ShouldBe("hello");
    }

    private static BrokerProperties CreateBrokerProperties(string? contentType) => new(
        MessageId: "msg-1",
        SequenceNumber: 1,
        CorrelationId: null,
        SessionId: null,
        ReplyToSessionId: null,
        EnqueuedTimeUtc: DateTime.UtcNow,
        ScheduledEnqueueTimeUtc: DateTime.UtcNow,
        TimeToLive: TimeSpan.FromMinutes(5),
        LockedUntilUtc: DateTime.UtcNow,
        ExpiresAtUtc: DateTime.UtcNow.AddHours(1),
        DeliveryCount: 1,
        Label: null,
        To: null,
        ReplyTo: null,
        PartitionKey: null,
        ContentType: contentType,
        DeadLetterReason: null,
        DeadLetterErrorDescription: null);
}


