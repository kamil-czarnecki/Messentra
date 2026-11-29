using Messentra.Features.Explorer.MessageGrid;
using Messentra.Features.Explorer.Summary;
using Shouldly;
using Xunit;
using static Messentra.UnitTests.Features.Explorer.Summary.SummaryTestData;

namespace Messentra.UnitTests.Features.Explorer.Summary;

public sealed class SummaryGroupingShould
{
    private static readonly SummaryField PayloadType = new(ColumnSource.AppProperty, "PayloadTypeId");

    [Fact]
    public void CountMessagesPerValueSortedDescending()
    {
        // Arrange
        ScannedMessage[] messages = [Scanned(1, "B"), Scanned(2, "A"), Scanned(3, "A"), Scanned(4, "A")];

        // Act
        var groups = SummaryGrouping.Group(messages, [PayloadType], breakDownByError: false);

        // Assert
        groups.Select(g => (g.Key[0], g.Count, g.Percent)).ShouldBe([("A", 3, 75d), ("B", 1, 25d)]);
        groups[0].SequenceNumbers.ShouldBe([2L, 3L, 4L]);
        groups[0].Errors.ShouldBeEmpty();
    }

    [Fact]
    public void GroupMissingValuesUnderNullKey()
    {
        // Arrange
        ScannedMessage[] messages = [Scanned(1, "A"), Scanned(2), Scanned(3)];

        // Act
        var groups = SummaryGrouping.Group(messages, [PayloadType], breakDownByError: false);

        // Assert
        groups[0].Key.ShouldBe([null]);
        groups[0].Count.ShouldBe(2);
    }

    [Fact]
    public void GroupByMultipleFields()
    {
        // Arrange
        var label = new SummaryField(ColumnSource.BrokerProperty, "Label");
        ScannedMessage[] messages = [Scanned(1, "A"), Scanned(2, "A"), Scanned(3, "B")];

        // Act
        var groups = SummaryGrouping.Group(messages, [PayloadType, label], breakDownByError: false);

        // Assert
        groups.Select(g => g.Key).ShouldBe([new string?[] { "A", null }, new string?[] { "B", null }]);
    }

    [Fact]
    public void BreakDownByReasonAndDescription_WhenRequested()
    {
        // Arrange
        ScannedMessage[] messages =
        [
            Scanned(1, "A", "R1", "D1"), Scanned(2, "A", "R2", "D2"), Scanned(3, "A", "R1", "D1"), Scanned(4, "B", "R1", "D1")
        ];

        // Act
        var groups = SummaryGrouping.Group(messages, [PayloadType], breakDownByError: true);

        // Assert
        var a = groups.Single(g => g.Key[0] == "A");
        a.Errors.Select(e => (e.Reason, e.Description, e.Count)).ShouldBe([("R1", "D1", 2), ("R2", "D2", 1)]);
        a.Errors[0].SequenceNumbers.ShouldBe([1L, 3L]);
    }

    [Fact]
    public void TrackMaxScanPositionPerRowAndErrorRow()
    {
        // Arrange
        ScannedMessage[] messages = [Scanned(1, "A", "R1"), Scanned(7, "A", "R2"), Scanned(3, "A", "R1")];

        // Act
        var group = SummaryGrouping.Group(messages, [PayloadType], breakDownByError: true).Single();

        // Assert
        group.MaxScanPosition.ShouldBe(7);
        group.Errors.Single(e => e.Reason == "R1").MaxScanPosition.ShouldBe(3);
    }
}
