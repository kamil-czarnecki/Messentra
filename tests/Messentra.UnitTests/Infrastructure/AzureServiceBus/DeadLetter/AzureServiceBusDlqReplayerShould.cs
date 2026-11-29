using System.Transactions;
using Azure.Messaging.ServiceBus;
using Messentra.Infrastructure.AzureServiceBus;
using Messentra.Infrastructure.AzureServiceBus.DeadLetter;
using Messentra.Infrastructure.AzureServiceBus.Factories;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Shouldly;
using Xunit;

namespace Messentra.UnitTests.Infrastructure.AzureServiceBus.DeadLetter;

public sealed class AzureServiceBusDlqReplayerShould
{
    private const string QueueName = "orders";
    private static readonly TimeSpan LockDuration = TimeSpan.FromSeconds(60);
    private readonly ConnectionInfo _info = new ConnectionInfo.ConnectionString("Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v");
    private readonly Mock<IAzureServiceBusClientFactory> _clientFactory = new();
    private readonly Mock<ServiceBusClient> _client = new();
    private readonly Mock<ServiceBusReceiver> _receiver = new();
    private readonly Mock<ServiceBusSender> _sender = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-11-29T12:00:00Z"));
    private readonly List<string> _calls = [];
    private readonly List<IReadOnlyList<ServiceBusMessage>> _sentBatches = [];
    private readonly Queue<IReadOnlyList<ServiceBusReceivedMessage>> _batches = new();
    private readonly List<ServiceBusReceivedMessage> _stillInDeadLetterQueue = [];
    private readonly List<DlqReplayResult> _progress = [];
    private readonly Dictionary<ServiceBusMessageBatch, List<ServiceBusMessage>> _batchContents = [];
    private int _messagesPerSendBatch = int.MaxValue;
    private Func<ServiceBusMessage, bool> _fitsInBatch = _ => true;
    private readonly AzureServiceBusDlqReplayer _sut;

    public AzureServiceBusDlqReplayerShould()
    {
        _clientFactory.Setup(x => x.CreateTransactionalClient(_info, It.IsAny<CancellationToken>())).ReturnsAsync(_client.Object);
        _client.Setup(x => x.CreateReceiver(QueueName, It.IsAny<ServiceBusReceiverOptions>())).Returns(_receiver.Object);
        _client.Setup(x => x.CreateReceiver("topic", "sub", It.IsAny<ServiceBusReceiverOptions>())).Returns(_receiver.Object);
        _client.Setup(x => x.CreateSender(It.IsAny<string>())).Returns(_sender.Object);
        _receiver
            .Setup(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _batches.Count > 0 ? _batches.Dequeue() : []);
        _receiver
            .Setup(x => x.PeekMessagesAsync(It.IsAny<int>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int max, long? from, CancellationToken _) =>
                _stillInDeadLetterQueue.Where(m => m.SequenceNumber >= from).OrderBy(m => m.SequenceNumber).Take(max).ToList());
        _receiver
            .Setup(x => x.CompleteMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<CancellationToken>()))
            .Callback<ServiceBusReceivedMessage, CancellationToken>((m, _) => _calls.Add($"complete:{m.SequenceNumber}"))
            .Returns(Task.CompletedTask);
        _receiver
            .Setup(x => x.AbandonMessageAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<IDictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback<ServiceBusReceivedMessage, IDictionary<string, object>, CancellationToken>((m, _, _) => _calls.Add($"abandon:{m.SequenceNumber}"))
            .Returns(Task.CompletedTask);
        _receiver
            .Setup(x => x.RenewMessageLockAsync(It.IsAny<ServiceBusReceivedMessage>(), It.IsAny<CancellationToken>()))
            .Callback<ServiceBusReceivedMessage, CancellationToken>((m, _) => _calls.Add($"renew:{m.SequenceNumber}"))
            .Returns(Task.CompletedTask);
        _sender
            .Setup(x => x.CreateMessageBatchAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var contents = new List<ServiceBusMessage>();
                var batch = ServiceBusModelFactory.ServiceBusMessageBatch(
                    256 * 1024, contents, new CreateMessageBatchOptions(),
                    m => contents.Count < _messagesPerSendBatch && _fitsInBatch(m));
                _batchContents[batch] = contents;
                return batch;
            });
        _sender
            .Setup(x => x.SendMessagesAsync(It.IsAny<ServiceBusMessageBatch>(), It.IsAny<CancellationToken>()))
            .Callback<ServiceBusMessageBatch, CancellationToken>((b, _) => _sentBatches.Add(_batchContents[b].ToList()))
            .Returns(Task.CompletedTask);
        _sut = new AzureServiceBusDlqReplayer(_clientFactory.Object, _time);
    }

    [Fact]
    public async Task SendTargetsOfAReceivedBatchAsOneBatchAndCompleteOnlyThem()
    {
        // Arrange
        _batches.Enqueue([Received(1), Received(2), Received(3)]);

        // Act
        var result = await Replay([1, 3]);

        // Assert
        (result.Replayed, result.Failed, result.NotFound, result.Unreachable).ShouldBe((2, 0, 0, 0));
        _sentBatches.Single().Count.ShouldBe(2);
        _calls.Where(c => c.StartsWith("complete")).Order().ShouldBe(["complete:1", "complete:3"]);
        result.ReplayedSequenceNumbers.ShouldBe([1L, 3L], ignoreOrder: true);
    }

    [Fact]
    public async Task AbandonNonTargetsAtTheEnd_NotBeforeAllTargetsHandled()
    {
        // Arrange
        _batches.Enqueue([Received(1), Received(2)]);
        _batches.Enqueue([Received(3)]);

        // Act
        await Replay([3]);

        // Assert
        _calls.IndexOf("abandon:1").ShouldBeGreaterThan(_calls.IndexOf("complete:3"));
        _calls.IndexOf("abandon:2").ShouldBeGreaterThan(_calls.IndexOf("complete:3"));
    }

    [Fact]
    public async Task MatchTargetsOutOfSequenceOrder()
    {
        // Arrange
        _batches.Enqueue([Received(5), Received(2), Received(9), Received(1)]);

        // Act
        var result = await Replay([1, 9]);

        // Assert
        result.Replayed.ShouldBe(2);
    }

    [Fact]
    public async Task SendCopyWithNewMessageIdAndWithoutDeadLetterProperties()
    {
        // Arrange
        _batches.Enqueue([Received(1, messageId: "original-id", sessionId: "session-1", payloadType: "CustomerCreated")]);

        // Act
        await Replay([1]);

        // Assert
        var copy = _sentBatches.Single().Single();
        copy.MessageId.ShouldNotBe("original-id");
        copy.MessageId.ShouldNotBeNullOrEmpty();
        copy.SessionId.ShouldBe("session-1");
        copy.Body.ToArray().ShouldBe(new byte[] { 0xFF, 0x01 });
        copy.ApplicationProperties["PayloadTypeId"].ShouldBe("CustomerCreated");
        copy.ApplicationProperties.Keys.ShouldNotContain("DeadLetterReason");
        copy.ApplicationProperties.Keys.ShouldNotContain("DeadLetterErrorDescription");
        copy.ApplicationProperties.Keys.ShouldNotContain("DeadLetterSource");
    }

    [Fact]
    public async Task SendToTopic_ForSubscriptionSource()
    {
        // Arrange
        _batches.Enqueue([Received(1)]);

        // Act
        await _sut.Replay(_info, new DlqReplaySource.Subscription("topic", "sub"), [1], 100, LockDuration, OnProgress, CancellationToken.None);

        // Assert
        _client.Verify(x => x.CreateSender("topic"), Times.Once);
        _client.Verify(x => x.CreateReceiver("topic", "sub", It.Is<ServiceBusReceiverOptions>(o =>
            o.SubQueue == SubQueue.DeadLetter && o.ReceiveMode == ServiceBusReceiveMode.PeekLock)), Times.Once);
    }

    [Fact]
    public async Task ReportNotFound_ForTargetsNoLongerInDeadLetterQueue()
    {
        // Arrange
        _batches.Enqueue([Received(1)]);

        // Act
        var result = await Replay([1, 2, 3]);

        // Assert
        (result.Replayed, result.NotFound, result.Unreachable).ShouldBe((1, 2, 0));
    }

    [Fact]
    public async Task ReportUnreachable_ForTargetsStillInDeadLetterQueueButNotHandedOut()
    {
        // Arrange
        _batches.Enqueue([Received(1), Received(2)]);
        _stillInDeadLetterQueue.Add(Received(7));

        // Act
        var result = await Replay([2, 7, 8]);

        // Assert
        (result.Replayed, result.NotFound, result.Unreachable).ShouldBe((1, 1, 1));
    }

    [Fact]
    public async Task RetryAnEmptyReceive_BeforeConcludingTheDeadLetterQueueStoppedHandingOutMessages()
    {
        // Arrange
        _batches.Enqueue([Received(1)]);
        _batches.Enqueue([]);
        _batches.Enqueue([Received(2)]);

        // Act
        var result = await Replay([2]);

        // Assert
        (result.Replayed, result.NotFound, result.Unreachable).ShouldBe((1, 0, 0));
    }

    [Fact]
    public async Task StopAtReceiveCap()
    {
        // Arrange
        _batches.Enqueue([Received(1), Received(2)]);
        _batches.Enqueue([Received(3)]);

        // Act
        var result = await Replay([3], maxMessagesToReceive: 2);

        // Assert
        result.Replayed.ShouldBe(0);
        _receiver.Verify(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ReportTargetsStillInDeadLetterQueueAsUnreachable_WhenStoppingAtReceiveCap()
    {
        // Arrange
        _batches.Enqueue([Received(1), Received(2)]);
        _stillInDeadLetterQueue.Add(Received(3));

        // Act
        var result = await Replay([3, 4], maxMessagesToReceive: 2);

        // Assert
        (result.Replayed, result.NotFound, result.Unreachable).ShouldBe((0, 1, 1));
    }

    [Fact]
    public async Task SkipAutoForwardedMessages()
    {
        // Arrange
        _batches.Enqueue([Received(1, deadLetterSource: "other-queue"), Received(2)]);

        // Act
        var result = await Replay([1, 2]);

        // Assert
        (result.Skipped, result.Replayed).ShouldBe((1, 1));
        result.SkippedSequenceNumbers.ShouldBe([1L]);
        _calls.ShouldContain("abandon:1");
        _calls.ShouldNotContain("complete:1");
    }

    [Fact]
    public async Task FailWholeBatchAndAbandonIt_WhenTheTransactionFails()
    {
        // Arrange
        _batches.Enqueue([Received(1), Received(2)]);
        _sender
            .Setup(x => x.SendMessagesAsync(It.IsAny<ServiceBusMessageBatch>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("quota exceeded", ServiceBusFailureReason.QuotaExceeded));

        // Act
        var result = await Replay([1, 2]);

        // Assert
        (result.Replayed, result.Failed).ShouldBe((0, 2));
        result.Failures.Select(f => f.SequenceNumber).ShouldBe([1L, 2L], ignoreOrder: true);
        result.Failures[0].Reason.ShouldStartWith("quota exceeded");
        _calls.ShouldContain("abandon:1");
        _calls.ShouldContain("abandon:2");
    }

    [Fact]
    public async Task SplitCopiesIntoSendBatchesThatFitTheSizeLimit_WithOneTransactionAndProgressEach()
    {
        // Arrange
        _messagesPerSendBatch = 2;
        _batches.Enqueue([Received(1), Received(2), Received(3), Received(4), Received(5)]);

        // Act
        var result = await Replay([1, 2, 3, 4, 5]);

        // Assert
        result.Replayed.ShouldBe(5);
        _sentBatches.Select(b => b.Count).ShouldBe([2, 2, 1]);
        _progress.Select(p => p.Replayed).ShouldBe([2, 4, 5]);
    }

    [Fact]
    public async Task FailOnlyTheSendBatchWhoseTransactionFails()
    {
        // Arrange
        _messagesPerSendBatch = 2;
        _batches.Enqueue([Received(1), Received(2), Received(3), Received(4)]);
        var sends = 0;
        _sender
            .Setup(x => x.SendMessagesAsync(It.IsAny<ServiceBusMessageBatch>(), It.IsAny<CancellationToken>()))
            .Returns(() => ++sends == 2
                ? Task.FromException(new ServiceBusException("quota exceeded", ServiceBusFailureReason.QuotaExceeded))
                : Task.CompletedTask);

        // Act
        var result = await Replay([1, 2, 3, 4]);

        // Assert
        (result.Replayed, result.Failed).ShouldBe((2, 2));
        result.ReplayedSequenceNumbers.ShouldBe([1L, 2L], ignoreOrder: true);
        result.Failures.Select(f => f.SequenceNumber).ShouldBe([3L, 4L], ignoreOrder: true);
        _calls.ShouldNotContain("abandon:1");
        _calls.ShouldContain("abandon:3");
    }

    [Fact]
    public async Task AbandonUnsentTargetsButNotCommittedOnes_WhenSavingProgressFailsMidBatch()
    {
        // Arrange
        _messagesPerSendBatch = 1;
        _batches.Enqueue([Received(1), Received(2), Received(3)]);

        // Act
        await Should.ThrowAsync<InvalidOperationException>(() => _sut.Replay(
            _info, new DlqReplaySource.Queue(QueueName), [1, 2, 3], 100, LockDuration,
            _ => throw new InvalidOperationException("database is locked"), CancellationToken.None));

        // Assert
        _calls.ShouldNotContain("abandon:1");
        _calls.ShouldContain("abandon:2");
        _calls.ShouldContain("abandon:3");
    }

    [Fact]
    public async Task AbandonUnsentTargetsButNotCommittedOnes_WhenCancelledMidBatch()
    {
        // Arrange
        _messagesPerSendBatch = 1;
        _batches.Enqueue([Received(1), Received(2), Received(3)]);
        var sends = 0;
        _sender
            .Setup(x => x.SendMessagesAsync(It.IsAny<ServiceBusMessageBatch>(), It.IsAny<CancellationToken>()))
            .Returns(() => ++sends == 2 ? Task.FromException(new OperationCanceledException()) : Task.CompletedTask);

        // Act
        await Should.ThrowAsync<OperationCanceledException>(() => Replay([1, 2, 3]));

        // Assert
        _calls.ShouldNotContain("abandon:1");
        _calls.ShouldContain("abandon:2");
        _calls.ShouldContain("abandon:3");
    }

    [Fact]
    public async Task FailAMessageTooLargeToSendOnItsOwn_AndReplayTheRest()
    {
        // Arrange
        _batches.Enqueue([Received(1), Received(2, payloadType: "Huge"), Received(3)]);
        _fitsInBatch = m => !(m.ApplicationProperties.TryGetValue("PayloadTypeId", out var type) && Equals(type, "Huge"));

        // Act
        var result = await Replay([1, 2, 3]);

        // Assert
        (result.Replayed, result.Failed).ShouldBe((2, 1));
        result.Failures.Single().SequenceNumber.ShouldBe(2);
        result.Failures.Single().Reason.ShouldContain("too large");
        _calls.ShouldContain("abandon:2");
    }

    [Fact]
    public async Task CountCommitFailureOnlyAsFailed()
    {
        // Arrange
        _batches.Enqueue([Received(1)]);
        _sender
            .Setup(x => x.SendMessagesAsync(It.IsAny<ServiceBusMessageBatch>(), It.IsAny<CancellationToken>()))
            .Callback(() => Transaction.Current!.EnlistVolatile(new AbortingEnlistment(), EnlistmentOptions.None))
            .Returns(Task.CompletedTask);

        // Act
        var result = await Replay([1]);

        // Assert
        (result.Replayed, result.Failed).ShouldBe((0, 1));
    }

    [Fact]
    public async Task RenewHeldLocksBeforeHalfLockPeriod()
    {
        // Arrange
        _receiver
            .SetupSequence(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Received(1)])
            .ReturnsAsync(() =>
            {
                _time.Advance(TimeSpan.FromSeconds(40));
                return [Received(2)];
            })
            .ReturnsAsync([Received(3)]);

        // Act
        await Replay([3]);

        // Assert
        _calls.ShouldContain("renew:1");
        _calls.ShouldNotContain("renew:2");
    }

    [Fact]
    public async Task RenewHeldLocksBetweenSendBatchesOfOneReceivedBatch()
    {
        // Arrange
        _messagesPerSendBatch = 1;
        _batches.Enqueue([Received(1), Received(2), Received(3)]);
        _sender
            .Setup(x => x.SendMessagesAsync(It.IsAny<ServiceBusMessageBatch>(), It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                _calls.Add("send");
                _time.Advance(TimeSpan.FromSeconds(40));
            })
            .Returns(Task.CompletedTask);

        // Act
        await Replay([2, 3]);

        // Assert
        var firstRenew = _calls.IndexOf("renew:1");
        firstRenew.ShouldBeGreaterThan(_calls.IndexOf("send"));
        firstRenew.ShouldBeLessThan(_calls.LastIndexOf("send"));
    }

    [Fact]
    public async Task KeepGoing_WhenRenewingAHeldLockFails()
    {
        // Arrange
        _receiver
            .SetupSequence(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Received(1)])
            .ReturnsAsync(() =>
            {
                _time.Advance(TimeSpan.FromSeconds(40));
                return [Received(2)];
            })
            .ReturnsAsync([Received(3)]);
        _receiver
            .Setup(x => x.RenewMessageLockAsync(It.Is<ServiceBusReceivedMessage>(m => m.SequenceNumber == 1), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("lock lost", ServiceBusFailureReason.MessageLockLost));

        // Act
        var result = await Replay([3]);

        // Assert
        result.Replayed.ShouldBe(1);
        _calls.ShouldNotContain("abandon:1");
    }

    [Fact]
    public async Task HoldAMessageAgain_WhenItComesBackAfterItsLockExpired()
    {
        // Arrange
        _batches.Enqueue([Received(1), Received(2)]);
        _batches.Enqueue([Received(1), Received(3)]);

        // Act
        var result = await Replay([3]);

        // Assert
        result.Replayed.ShouldBe(1);
        _calls.Count(c => c == "abandon:1").ShouldBe(1);
    }

    [Fact]
    public async Task ReportCumulativeProgressAfterEachCommittedBatch()
    {
        // Arrange
        _batches.Enqueue([Received(1), Received(2)]);
        _batches.Enqueue([Received(3)]);

        // Act
        await Replay([1, 2, 3]);

        // Assert
        _progress.Select(p => p.Replayed).ShouldBe([2, 3]);
        _progress[^1].ReplayedSequenceNumbers.ShouldBe([1L, 2L, 3L], ignoreOrder: true);
    }

    [Fact]
    public async Task AbandonHeldMessages_WhenCancelled()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        _receiver
            .SetupSequence(x => x.ReceiveMessagesAsync(It.IsAny<int>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Received(1)])
            .ThrowsAsync(new OperationCanceledException(cts.Token));
        cts.Cancel();

        // Act
        await Should.ThrowAsync<OperationCanceledException>(() =>
            _sut.Replay(_info, new DlqReplaySource.Queue(QueueName), [5], 100, LockDuration, OnProgress, cts.Token));

        // Assert
        _calls.ShouldContain("abandon:1");
    }

    [Fact]
    public async Task DisposeTransactionalClient()
    {
        // Arrange
        _batches.Enqueue([Received(1)]);

        // Act
        await Replay([1]);

        // Assert
        _client.Verify(x => x.DisposeAsync(), Times.Once);
    }

    private Task OnProgress(DlqReplayResult progress)
    {
        _progress.Add(progress);
        return Task.CompletedTask;
    }

    private Task<DlqReplayResult> Replay(long[] targets, int maxMessagesToReceive = 100) =>
        _sut.Replay(_info, new DlqReplaySource.Queue(QueueName), targets, maxMessagesToReceive, LockDuration, OnProgress, CancellationToken.None);

    private ServiceBusReceivedMessage Received(
        long sequenceNumber,
        string? messageId = null,
        string? sessionId = null,
        string? payloadType = null,
        string? deadLetterSource = null)
    {
        var properties = new Dictionary<string, object>
        {
            ["DeadLetterReason"] = "NullReference",
            ["DeadLetterErrorDescription"] = "Object reference not set"
        };
        if (payloadType is not null)
            properties["PayloadTypeId"] = payloadType;

        return ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromBytes(new byte[] { 0xFF, 0x01 }),
            messageId: messageId ?? $"msg-{sequenceNumber}",
            sessionId: sessionId,
            sequenceNumber: sequenceNumber,
            lockTokenGuid: Guid.NewGuid(),
            lockedUntil: _time.GetUtcNow() + LockDuration,
            deadLetterSource: deadLetterSource,
            properties: properties);
    }

    private sealed class AbortingEnlistment : IEnlistmentNotification
    {
        public void Prepare(PreparingEnlistment preparingEnlistment) => preparingEnlistment.ForceRollback();
        public void Commit(Enlistment enlistment) => enlistment.Done();
        public void Rollback(Enlistment enlistment) => enlistment.Done();
        public void InDoubt(Enlistment enlistment) => enlistment.Done();
    }
}
