using Messentra.Features.Explorer.Messages;
using Messentra.Features.Explorer.Summary;
using Moq;
using Shouldly;
using Xunit;
using static Messentra.UnitTests.Features.Explorer.Summary.SummaryTestData;

namespace Messentra.UnitTests.Features.Explorer.Summary;

public sealed class MessageSummaryStoreShould
{
    private static readonly SummaryKey KeyA = new("NS", "queue-a", SubQueue.DeadLetter);
    private static readonly SummaryKey KeyB = new("NS", "queue-b", SubQueue.DeadLetter);

    [Fact]
    public void KeepUpTo500MbOfBodiesByDefault()
    {
        // Arrange & Act
        var budget = MessageSummaryStore.DefaultBodyBudgetBytes;

        // Assert
        budget.ShouldBe(500L * 1024 * 1024);
    }

    [Fact]
    public void KeepSummariesPerKey()
    {
        // Arrange
        var sut = new MessageSummaryStore();
        sut.Reset(KeyA);
        sut.Reset(KeyB);

        // Act
        sut.Append(KeyA, [Message(1), Message(2)]);
        sut.Append(KeyB, [Message(1)]);

        // Assert
        sut.Get(KeyA)!.Messages.Count.ShouldBe(2);
        sut.Get(KeyB)!.Messages.Count.ShouldBe(1);
    }

    [Fact]
    public void IgnoreAlreadyScannedSequenceNumbers()
    {
        // Arrange
        var sut = new MessageSummaryStore();
        sut.Reset(KeyA);
        sut.Append(KeyA, [Message(1), Message(2)]);

        // Act
        var added = sut.Append(KeyA, [Message(2), Message(3)]);

        // Assert
        added.ShouldBe(1);
        sut.Get(KeyA)!.Messages.Select(m => m.BrokerProperties.SequenceNumber).ShouldBe([1L, 2L, 3L]);
        sut.Get(KeyA)!.LastSequenceNumber.ShouldBe(3);
    }

    [Fact]
    public void AssignIncreasingScanPositions()
    {
        // Arrange
        var sut = new MessageSummaryStore();
        sut.Reset(KeyA);

        // Act
        sut.Append(KeyA, [Message(10), Message(5)]);
        sut.Append(KeyA, [Message(20)]);

        // Assert
        sut.Get(KeyA)!.Messages.Select(m => m.ScanPosition).ShouldBe([1, 2, 3]);
    }

    [Fact]
    public void KeepBodiesWithinSharedBudget()
    {
        // Arrange
        var sut = new MessageSummaryStore(bodyBudgetBytes: 100);
        sut.Reset(KeyA);
        sut.Append(KeyA, [Message(1, bodyBytes: 60)]);
        sut.Reset(KeyB);

        // Act
        sut.Append(KeyB, [Message(1, bodyBytes: 60)]);

        // Assert
        sut.Get(KeyB)!.Messages[0].Body.ShouldNotBeNull();
        sut.Get(KeyA)!.Messages[0].Body.ShouldBeNull();
        sut.Get(KeyA)!.BodiesTruncated.ShouldBeTrue();
        sut.Get(KeyB)!.BodiesTruncated.ShouldBeFalse();
    }

    [Fact]
    public void StopKeepingBodies_WhenBudgetCannotBeFreed()
    {
        // Arrange
        var sut = new MessageSummaryStore(bodyBudgetBytes: 100);
        sut.Reset(KeyA);

        // Act
        sut.Append(KeyA, [Message(1, bodyBytes: 60), Message(2, bodyBytes: 60)]);

        // Assert
        var summary = sut.Get(KeyA)!;
        summary.Messages[0].Body.ShouldNotBeNull();
        summary.Messages[1].Body.ShouldBeNull();
        summary.BodiesTruncated.ShouldBeTrue();
        summary.Messages.Count.ShouldBe(2);
    }

    [Fact]
    public void StopAtRecordCap()
    {
        // Arrange
        var sut = new MessageSummaryStore(recordCap: 3);
        sut.Reset(KeyA);

        // Act
        var added = sut.Append(KeyA, [Message(1), Message(2), Message(3), Message(4), Message(5)]);

        // Assert
        added.ShouldBe(3);
        sut.Get(KeyA)!.Messages.Count.ShouldBe(3);
        sut.Get(KeyA)!.IsAtRecordCap.ShouldBeTrue();
    }

    [Fact]
    public void ResetReplacesSummary()
    {
        // Arrange
        var sut = new MessageSummaryStore();
        sut.Reset(KeyA);
        sut.Append(KeyA, [Message(1)]);

        // Act
        sut.Reset(KeyA);

        // Assert
        sut.Get(KeyA)!.Messages.ShouldBeEmpty();
        sut.Get(KeyA)!.LastSequenceNumber.ShouldBeNull();
    }

    [Fact]
    public void RaiseChangedOnAppend()
    {
        // Arrange
        var sut = new MessageSummaryStore();
        sut.Reset(KeyA);
        SummaryKey? changed = null;
        sut.Changed += key => changed = key;

        // Act
        sut.Append(KeyA, [Message(1)]);

        // Assert
        changed.ShouldBe(KeyA);
    }

    [Fact]
    public void IgnoreAppend_ForUnknownOrRemovedSummary()
    {
        // Arrange
        var sut = new MessageSummaryStore();

        // Act
        var added = sut.Append(KeyA, [Message(1)]);

        // Assert
        added.ShouldBe(0);
        sut.Get(KeyA).ShouldBeNull();
    }

    [Fact]
    public void KeepOnlySummariesOfOneResource()
    {
        // Arrange
        var sut = new MessageSummaryStore();
        var keyAActive = KeyA with { SubQueue = SubQueue.Active };
        sut.Reset(KeyA);
        sut.Reset(keyAActive);
        sut.Reset(KeyB);

        // Act
        sut.KeepOnly("NS", "queue-a");

        // Assert
        sut.Get(KeyA).ShouldNotBeNull();
        sut.Get(keyAActive).ShouldNotBeNull();
        sut.Get(KeyB).ShouldBeNull();
    }

    private static ServiceBusMessage Message(long sequenceNumber, int bodyBytes = 2) =>
        new(
            new MessageDto(
                MessageBody.FromText(new string('x', bodyBytes)),
                Broker(sequenceNumber),
                new Dictionary<string, object>()),
            new Mock<IServiceBusMessageContext>().Object);
}
