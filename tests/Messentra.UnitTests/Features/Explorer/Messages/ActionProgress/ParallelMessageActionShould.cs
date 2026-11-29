using System.Collections.Concurrent;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Explorer.Messages.ActionProgress;
using Moq;
using Shouldly;
using Xunit;

namespace Messentra.UnitTests.Features.Explorer.Messages.ActionProgress;

public sealed class ParallelMessageActionShould
{
    private const int MessageCount = 1000;

    [Fact]
    public async Task ReportConsistentProgressInOrder_WhenOperationsRunConcurrently()
    {
        // Arrange
        var messages = BuildMessages(MessageCount);
        var progress = new RecordingProgress();

        // Act
        await ParallelMessageAction.RunAsync(messages, [], progress, CancellationToken.None, FailEverySecondMessage);

        // Assert
        var updates = progress.Updates;
        updates.Count.ShouldBe(MessageCount);
        updates.Select(x => x.Succeeded + x.Failed).ShouldBe(Enumerable.Range(1, MessageCount));
        updates.ShouldAllBe(x => x.Pending == MessageCount - x.Succeeded - x.Failed);
        (updates[^1].Succeeded, updates[^1].Failed, updates[^1].Pending).ShouldBe((MessageCount / 2, MessageCount / 2, 0));
    }

    [Fact]
    public async Task ReportEveryFailureWithItsMessage()
    {
        // Arrange
        var messages = BuildMessages(MessageCount);
        var progress = new RecordingProgress();
        var successful = new ConcurrentBag<ServiceBusMessage>();

        // Act
        await ParallelMessageAction.RunAsync(messages, successful, progress, CancellationToken.None, FailEverySecondMessage);

        // Assert
        var failures = progress.Updates.Where(x => x.FailedMessageId is not null).ToList();
        failures.Select(x => x.FailedMessageId).Distinct().Count().ShouldBe(MessageCount / 2);
        failures.ShouldAllBe(x => x.FailedReason == "lock-lost");
        successful.Count.ShouldBe(MessageCount / 2);
    }

    private static async Task FailEverySecondMessage(ServiceBusMessage message, CancellationToken ct)
    {
        await Task.Yield();
        if (message.Message.BrokerProperties.SequenceNumber % 2 == 0)
            throw new InvalidOperationException("lock-lost");
    }

    private static List<ServiceBusMessage> BuildMessages(int count) =>
        Enumerable.Range(1, count).Select(i =>
        {
            var brokerProperties = new BrokerProperties(
                MessageId: $"msg-{i}", SequenceNumber: i,
                CorrelationId: null, SessionId: null, ReplyToSessionId: null,
                EnqueuedTimeUtc: DateTime.UtcNow, ScheduledEnqueueTimeUtc: DateTime.UtcNow,
                TimeToLive: TimeSpan.FromDays(1), LockedUntilUtc: DateTime.UtcNow.AddMinutes(5),
                ExpiresAtUtc: DateTime.UtcNow.AddDays(1), DeliveryCount: 1,
                Label: null, To: null, ReplyTo: null, PartitionKey: null, ContentType: null,
                DeadLetterReason: null, DeadLetterErrorDescription: null);
            var dto = new MessageDto(MessageBody.FromText("body"), brokerProperties, new Dictionary<string, object>());
            return new ServiceBusMessage(dto, new Mock<IServiceBusMessageContext>().Object);
        }).ToList();

    // Records updates in the order Report is called - the order Progress<T> posts them to the dialog
    private sealed class RecordingProgress : IProgress<ActionProgressUpdate>
    {
        private readonly Lock _lock = new();
        private readonly List<ActionProgressUpdate> _updates = [];

        public List<ActionProgressUpdate> Updates
        {
            get { lock (_lock) return [.. _updates]; }
        }

        public void Report(ActionProgressUpdate value)
        {
            lock (_lock) _updates.Add(value);
        }
    }
}
