using Azure.Messaging.ServiceBus;
using Messentra.Features.Explorer.Messages;
using Messentra.Infrastructure.AzureServiceBus;
using Messentra.Infrastructure.AzureServiceBus.Factories;
using Messentra.Infrastructure.AzureServiceBus.Queues;
using Moq;
using Shouldly;
using Xunit;
using SubQueue = Messentra.Features.Explorer.Messages.SubQueue;

namespace Messentra.UnitTests.Infrastructure.AzureServiceBus.Queues;

public sealed class AzureServiceBusQueueMessagesProviderShould
{
    private const string ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=testkey=";
    private const string QueueName = "my-queue";

    private readonly Mock<IAzureServiceBusClientFactory> _clientFactory = new();
    private readonly Mock<ServiceBusClient> _client = new();
    private readonly Mock<ServiceBusReceiver> _receiver = new();
    private readonly AzureServiceBusQueueMessagesProvider _sut;

    public AzureServiceBusQueueMessagesProviderShould()
    {
        _clientFactory
            .Setup(x => x.CreateClient(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(_client.Object);

        _client
            .Setup(x => x.CreateReceiver(It.IsAny<string>(), It.IsAny<ServiceBusReceiverOptions>()))
            .Returns(_receiver.Object);

        _sut = new AzureServiceBusQueueMessagesProvider(_clientFactory.Object);
    }

    [Fact]
    public async Task Get_PeekMode_CallsPeekMessagesAsync()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Peek, FetchReceiveMode.PeekLock, 5, null, TimeSpan.FromSeconds(10));
        var messages = CreateMessages(5);

        _receiver
            .Setup(x => x.PeekMessagesAsync(5, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(messages);

        // Act
        var result = await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        result.Count.ShouldBe(5);
        _receiver.Verify(x => x.PeekMessagesAsync(5, null, It.IsAny<CancellationToken>()), Times.Once);
        _receiver.Verify(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Get_ReceiveMode_CallsReceiveMessagesAsync()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.PeekLock, 5, null, TimeSpan.FromSeconds(10));
        var messages = CreateMessages(5);

        _receiver
            .Setup(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(messages);

        // Act
        var result = await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        result.Count.ShouldBe(5);
        _receiver.Verify(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()), Times.Once);
        _receiver.Verify(x => x.PeekMessagesAsync(It.IsAny<int>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Get_PeekMode_PassesStartSequenceNumber()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Peek, FetchReceiveMode.PeekLock, 3, 42L, TimeSpan.FromSeconds(10));

        _receiver
            .Setup(x => x.PeekMessagesAsync(3, 42L, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(3));

        // Act
        await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        _receiver.Verify(x => x.PeekMessagesAsync(3, 42L, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Get_DeadLetterSubQueue_CreatesReceiverWithDeadLetterSubQueue()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Peek, FetchReceiveMode.PeekLock, 1, null, TimeSpan.FromSeconds(10), SubQueue.DeadLetter);

        _receiver
            .Setup(x => x.PeekMessagesAsync(It.IsAny<int>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(1));

        // Act
        await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        _client.Verify(x => x.CreateReceiver(
            QueueName,
            It.Is<ServiceBusReceiverOptions>(o => o.SubQueue == Azure.Messaging.ServiceBus.SubQueue.DeadLetter)),
            Times.Once);
    }

    [Fact]
    public async Task Get_ActiveSubQueue_CreatesReceiverWithNoneSubQueue()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Peek, FetchReceiveMode.PeekLock, 1, null, TimeSpan.FromSeconds(10));

        _receiver
            .Setup(x => x.PeekMessagesAsync(It.IsAny<int>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(1));

        // Act
        await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        _client.Verify(x => x.CreateReceiver(
            QueueName,
            It.Is<ServiceBusReceiverOptions>(o => o.SubQueue == Azure.Messaging.ServiceBus.SubQueue.None)),
            Times.Once);
    }

    [Fact]
    public async Task Get_PeekMode_UsesReceiveModeOfPeekLock()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Peek, FetchReceiveMode.PeekLock, 1, null, TimeSpan.FromSeconds(10));

        _receiver
            .Setup(x => x.PeekMessagesAsync(It.IsAny<int>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(1));

        // Act
        await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        _client.Verify(x => x.CreateReceiver(
            QueueName,
            It.Is<ServiceBusReceiverOptions>(o => o.ReceiveMode == ServiceBusReceiveMode.PeekLock)),
            Times.Once);
    }

    [Fact]
    public async Task Get_ReceiveModeReceiveAndDelete_UsesReceiveAndDeleteMode()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.ReceiveAndDelete, 1, null, TimeSpan.FromSeconds(10));

        _receiver
            .Setup(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(1));

        // Act
        await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        _client.Verify(x => x.CreateReceiver(
            QueueName,
            It.Is<ServiceBusReceiverOptions>(o => o.ReceiveMode == ServiceBusReceiveMode.ReceiveAndDelete)),
            Times.Once);
    }

    [Fact]
    public async Task Get_ReceiveModeReceiveAndDelete_DisposesReceiver()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.ReceiveAndDelete, 1, null, TimeSpan.FromSeconds(10));

        _receiver
            .Setup(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(1));

        // Act
        await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        _receiver.Verify(x => x.DisposeAsync(), Times.Once);
    }

    [Fact]
    public async Task Get_ReceiveModePeekLock_DoesNotDisposeReceiver()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.PeekLock, 1, null, TimeSpan.FromSeconds(10));

        _receiver
            .Setup(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(1));

        // Act
        await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        _receiver.Verify(x => x.DisposeAsync(), Times.Never);
    }

    [Fact]
    public async Task Get_PeekMode_DisposesReceiver()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Peek, FetchReceiveMode.PeekLock, 1, null, TimeSpan.FromSeconds(10));

        _receiver
            .Setup(x => x.PeekMessagesAsync(It.IsAny<int>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(1));

        // Act
        await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        _receiver.Verify(x => x.DisposeAsync(), Times.Once);
    }

    [Fact]
    public async Task Get_ReceiveModeReceiveAndDelete_CreatesReceiverWithPrefetchCountZero()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.ReceiveAndDelete, 1, null, TimeSpan.FromSeconds(10));

        _receiver
            .Setup(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(1));

        // Act
        await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        _client.Verify(x => x.CreateReceiver(
            QueueName,
            It.Is<ServiceBusReceiverOptions>(o => o.PrefetchCount == 0)), Times.Once);
    }

    [Fact]
    public async Task Get_ReceiveModePeekLock_CreatesReceiverWithPrefetchCountZero()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.PeekLock, 1, null, TimeSpan.FromSeconds(10));

        _receiver
            .Setup(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(1));

        // Act
        await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        _client.Verify(x => x.CreateReceiver(
            QueueName,
            It.Is<ServiceBusReceiverOptions>(o => o.PrefetchCount == 0)), Times.Once);
    }

    [Fact]
    public async Task Get_StopsFetchingWhenBatchIsEmpty()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.PeekLock, 10, null, TimeSpan.FromSeconds(10));

        _receiver
            .SetupSequence(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(3))
            .ReturnsAsync([]);

        // Act
        var result = await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        result.Count.ShouldBe(3);
        _receiver.Verify(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Get_FetchesMultipleBatchesUntilMessageCountReached()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.PeekLock, 5, null, TimeSpan.FromSeconds(10));

        _receiver
            .SetupSequence(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(3))
            .ReturnsAsync(CreateMessages(2));

        // Act
        var result = await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        result.Count.ShouldBe(5);
        _receiver.Verify(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Get_PeekMode_FetchesMultipleBatchesUsingAdvancedSequence()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Peek, FetchReceiveMode.PeekLock, 4, null, TimeSpan.FromSeconds(10));
        var firstBatch = CreateMessages(2, startSequenceNumber: 10);
        var secondBatch = CreateMessages(2, startSequenceNumber: 12);

        _receiver
            .SetupSequence(x => x.PeekMessagesAsync(It.IsAny<int>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(firstBatch)
            .ReturnsAsync(secondBatch);

        // Act
        var result = await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        result.Count.ShouldBe(4);
        _receiver.Verify(x => x.PeekMessagesAsync(4, null, It.IsAny<CancellationToken>()), Times.Once);
        _receiver.Verify(x => x.PeekMessagesAsync(2, 12, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Get_ReturnsEmptyCollection_WhenFirstBatchIsEmpty()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.PeekLock, 5, null, TimeSpan.FromSeconds(10));

        _receiver
            .Setup(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        // Act
        var result = await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task Get_MapsMessageBodyAndBrokerProperties()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Peek, FetchReceiveMode.PeekLock, 1, null, TimeSpan.FromSeconds(10));
        var rawMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString("{\"key\":\"value\"}"),
            messageId: "msg-1",
            sequenceNumber: 100,
            correlationId: "corr-1",
            subject: "test-subject",
            contentType: "application/json");

        _receiver
            .Setup(x => x.PeekMessagesAsync(1, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([rawMessage]);

        // Act
        var result = await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        var msg = result.Single();
        msg.Message.Body.Text.ShouldBe("{\"key\":\"value\"}");
        msg.Message.BrokerProperties.MessageId.ShouldBe("msg-1");
        msg.Message.BrokerProperties.SequenceNumber.ShouldBe(100L);
        msg.Message.BrokerProperties.CorrelationId.ShouldBe("corr-1");
        msg.Message.BrokerProperties.Label.ShouldBe("test-subject");
        msg.Message.BrokerProperties.ContentType.ShouldBe("application/json");
    }

    [Fact]
    public async Task Get_CreatesReceiverWithCorrectQueueName()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Peek, FetchReceiveMode.PeekLock, 1, null, TimeSpan.FromSeconds(10));

        _receiver
            .Setup(x => x.PeekMessagesAsync(It.IsAny<int>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(1));

        // Act
        await _sut.Get(info, "specific-queue", options, CancellationToken.None);

        // Assert
        _client.Verify(x => x.CreateReceiver("specific-queue", It.IsAny<ServiceBusReceiverOptions>()), Times.Once);
    }

    [Fact]
    public async Task Get_PeekMode_ReturnsPeekMessageContext()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Peek, FetchReceiveMode.PeekLock, 1, null, TimeSpan.FromSeconds(10));

        _receiver
            .Setup(x => x.PeekMessagesAsync(1, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(1));

        // Act
        var result = await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        result.Single().MessageContext.ShouldBeOfType<AzureServiceBusMessagePeekContext>();
    }

    [Fact]
    public async Task Get_ReceiveModePeekLock_ReturnsPeekLockMessageContext()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.PeekLock, 1, null, TimeSpan.FromSeconds(10));

        _receiver
            .Setup(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(1));

        // Act
        var result = await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        result.Single().MessageContext.ShouldBeOfType<AzureServiceBusMessagePeekLockContext>();
    }

    [Fact]
    public async Task Get_ReceiveModeReceiveAndDelete_ReturnsReceiveAndDeleteMessageContext()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.ReceiveAndDelete, 1, null, TimeSpan.FromSeconds(10));

        _receiver
            .Setup(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(1));

        // Act
        var result = await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        result.Single().MessageContext.ShouldBeOfType<AzureServiceBusMessageReceiveAndDeleteContext>();
    }

    [Fact]
    public async Task Get_ReceiveModeReceiveAndDelete_ReturnsAlreadyReceivedMessages_WhenLaterBatchFails()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.ReceiveAndDelete, 10, null, TimeSpan.FromSeconds(1));

        _receiver
            .SetupSequence(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(2))
            .ThrowsAsync(new ServiceBusException("connection dropped", ServiceBusFailureReason.ServiceCommunicationProblem));

        // Act
        var result = await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        result.Count.ShouldBe(2);
        _receiver.Verify(x => x.DisposeAsync(), Times.Once);
    }

    [Fact]
    public async Task Get_ReceiveModeReceiveAndDelete_InvalidatesClientAndReturnsReceivedMessages_WhenLaterBatchFailsWithConnectionError()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.ReceiveAndDelete, 10, null, TimeSpan.FromSeconds(1));

        _receiver
            .SetupSequence(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(2))
            .ThrowsAsync(new HttpRequestException("connection reset"));

        _clientFactory
            .Setup(x => x.InvalidateClient(ConnectionString))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        result.Count.ShouldBe(2);
        _clientFactory.Verify(x => x.InvalidateClient(ConnectionString), Times.Once);
    }

    [Fact]
    public async Task Get_ReceiveModeReceiveAndDelete_DoesNotInvalidateClient_WhenLaterBatchFailsWithTransientError()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.ReceiveAndDelete, 10, null, TimeSpan.FromSeconds(1));

        _receiver
            .SetupSequence(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(2))
            .ThrowsAsync(new ServiceBusException("connection dropped", ServiceBusFailureReason.ServiceCommunicationProblem));

        // Act
        var result = await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        result.Count.ShouldBe(2);
        _clientFactory.Verify(x => x.InvalidateClient(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Get_ReceiveModeReceiveAndDelete_Throws_WhenFirstBatchFails()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.ReceiveAndDelete, 10, null, TimeSpan.FromSeconds(1));

        _receiver
            .Setup(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("connection dropped", ServiceBusFailureReason.ServiceCommunicationProblem));

        // Act
        var act = () => _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        await Should.ThrowAsync<ServiceBusException>(act);
    }

    [Fact]
    public async Task Get_ReceiveModePeekLock_Throws_WhenLaterBatchFails()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Receive, FetchReceiveMode.PeekLock, 10, null, TimeSpan.FromSeconds(1));

        _receiver
            .SetupSequence(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMessages(2))
            .ThrowsAsync(new ServiceBusException("connection dropped", ServiceBusFailureReason.ServiceCommunicationProblem));

        // Act
        var act = () => _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        await Should.ThrowAsync<ServiceBusException>(act);
    }

    [Fact]
    public async Task Get_PreservesNonUtf8MessageBodyBytes()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Peek, FetchReceiveMode.PeekLock, 1, null, TimeSpan.FromSeconds(10));
        byte[] bodyBytes = [0xFF, 0xFE, 0x00, 0x80, 0x1F, 0x8B];
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: new BinaryData(bodyBytes),
            messageId: "binary-msg",
            sequenceNumber: 1);

        _receiver
            .Setup(x => x.PeekMessagesAsync(1, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([message]);

        // Act
        var result = await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        var body = result.Single().Message.Body;
        body.Type.ShouldBe(BodyType.Binary);
        body.Bytes.ToArray().ShouldBe(bodyBytes);
    }

    [Fact]
    public async Task Get_MapsDeadLetterSource()
    {
        // Arrange
        var info = new ConnectionInfo.ConnectionString(ConnectionString);
        var options = new FetchMessagesOptions(FetchMode.Peek, FetchReceiveMode.PeekLock, 1, null, TimeSpan.FromSeconds(10), SubQueue.DeadLetter);
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "fwd", sequenceNumber: 1, deadLetterSource: "other-queue");
        _receiver
            .Setup(x => x.PeekMessagesAsync(1, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([message]);

        // Act
        var result = await _sut.Get(info, QueueName, options, CancellationToken.None);

        // Assert
        result.Single().Message.BrokerProperties.DeadLetterSource.ShouldBe("other-queue");
    }

    private static IReadOnlyList<ServiceBusReceivedMessage> CreateMessages(int count, long startSequenceNumber = 0) =>
        Enumerable.Range(0, count)
            .Select(i => ServiceBusModelFactory.ServiceBusReceivedMessage(
                body: BinaryData.FromString($"message-{i}"),
                messageId: $"id-{i}",
                sequenceNumber: startSequenceNumber + i))
            .ToList();
}

