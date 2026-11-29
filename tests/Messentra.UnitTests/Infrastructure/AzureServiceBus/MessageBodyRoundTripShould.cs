using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Messaging.ServiceBus;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Explorer.Messages.SendMessage;
using Messentra.Features.Jobs.Stages;
using Messentra.Infrastructure.AzureServiceBus;
using Messentra.Infrastructure.AzureServiceBus.Factories;
using Messentra.Infrastructure.AzureServiceBus.Queues;
using Moq;
using Shouldly;
using Xunit;
using DatabaseJsonSerializerOptions = Messentra.Infrastructure.Database.JsonSerializerOptions;
using ServiceBusMessage = Azure.Messaging.ServiceBus.ServiceBusMessage;

namespace Messentra.UnitTests.Infrastructure.AzureServiceBus;

public sealed class MessageBodyRoundTripShould
{
    private const string ConnectionString =
        "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=testkey=";
    private const string QueueName = "my-queue";

    private static readonly byte[] BinaryBody = [0xFF, 0xFE, 0x00, 0x80, 0x1F, 0x8B];
    private static readonly byte[] JsonBody = Encoding.UTF8.GetBytes("{\"orderId\":42,\"note\":\"zażółć\"}");

    private readonly Mock<IAzureServiceBusClientFactory> _clientFactory = new();
    private readonly Mock<ServiceBusClient> _client = new();
    private readonly Mock<ServiceBusReceiver> _receiver = new();
    private readonly Mock<ServiceBusSender> _sender = new();
    private readonly List<ServiceBusMessage> _sentMessages = [];
    private readonly ConnectionInfo _info = new ConnectionInfo.ConnectionString(ConnectionString);

    public MessageBodyRoundTripShould()
    {
        _clientFactory
            .Setup(x => x.CreateClient(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(_client.Object);
        _client
            .Setup(x => x.CreateReceiver(It.IsAny<string>(), It.IsAny<ServiceBusReceiverOptions>()))
            .Returns(_receiver.Object);
        _client
            .Setup(x => x.CreateSender(It.IsAny<string>()))
            .Returns(_sender.Object);
        _sender
            .Setup(x => x.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()))
            .Callback<ServiceBusMessage, CancellationToken>((message, _) => _sentMessages.Add(message))
            .Returns(Task.CompletedTask);
    }

    [Theory]
    [MemberData(nameof(Bodies))]
    public async Task ResendMessageWithOriginalBodyBytes(byte[] bodyBytes, string contentType)
    {
        // Arrange
        var fetched = await FetchSingleMessage(bodyBytes, contentType);
        var batchItem = MessageEditModel.FromMessageDto(fetched.Message).ToSendMessageBatchItem(1);
        var sut = new AzureServiceBusSender(_clientFactory.Object);

        // Act
        await sut.Send(_info, QueueName, batchItem, CancellationToken.None);

        // Assert
        _sentMessages.Single().Body.ToArray().ShouldBe(bodyBytes);
    }

    [Theory]
    [MemberData(nameof(NonJsonBodies))]
    public async Task ExportAndImportMessageWithOriginalBodyBytes(byte[] bodyBytes, string contentType)
    {
        // Arrange
        var fetched = await FetchSingleMessage(bodyBytes, contentType);
        var exportedJson = JsonSerializer.Serialize(
            ServiceBusMessageDto.From(fetched.Message), DatabaseJsonSerializerOptions.Default);
        var imported = JsonSerializer.Deserialize<ServiceBusMessageDto>(exportedJson, DatabaseJsonSerializerOptions.Default)!;
        var sut = new AzureServiceBusSender(_clientFactory.Object);

        // Act
        await sut.Send(_info, QueueName, imported, CancellationToken.None);

        // Assert
        _sentMessages.Single().Body.ToArray().ShouldBe(bodyBytes);
    }

    [Fact]
    public async Task ExportAndImportJsonMessageWithEquivalentJsonBody()
    {
        // Arrange
        var fetched = await FetchSingleMessage(JsonBody, "application/json");
        var exportedJson = JsonSerializer.Serialize(
            ServiceBusMessageDto.From(fetched.Message), DatabaseJsonSerializerOptions.Default);
        var imported = JsonSerializer.Deserialize<ServiceBusMessageDto>(exportedJson, DatabaseJsonSerializerOptions.Default)!;
        var sut = new AzureServiceBusSender(_clientFactory.Object);

        // Act
        await sut.Send(_info, QueueName, imported, CancellationToken.None);

        // Assert
        JsonNode.DeepEquals(
                JsonNode.Parse(_sentMessages.Single().Body.ToString()),
                JsonNode.Parse(Encoding.UTF8.GetString(JsonBody)))
            .ShouldBeTrue();
    }

    public static TheoryData<byte[], string> NonJsonBodies() => new()
    {
        { BinaryBody, "application/octet-stream" },
        { Encoding.UTF8.GetBytes("plain text body"), "text/plain" }
    };

    public static TheoryData<byte[], string> Bodies() => new()
    {
        { BinaryBody, "application/octet-stream" },
        { JsonBody, "application/json" },
        { Encoding.UTF8.GetBytes("plain text body"), "text/plain" }
    };

    private async Task<Messentra.Features.Explorer.Messages.ServiceBusMessage> FetchSingleMessage(
        byte[] bodyBytes,
        string contentType)
    {
        var received = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: new BinaryData(bodyBytes),
            messageId: "msg-1",
            contentType: contentType,
            sequenceNumber: 1);
        _receiver
            .Setup(x => x.PeekMessagesAsync(1, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([received]);
        var provider = new AzureServiceBusQueueMessagesProvider(_clientFactory.Object);
        var options = new FetchMessagesOptions(FetchMode.Peek, FetchReceiveMode.PeekLock, 1, null, TimeSpan.FromSeconds(1));

        var result = await provider.Get(_info, QueueName, options, CancellationToken.None);
        return result.Single();
    }
}
