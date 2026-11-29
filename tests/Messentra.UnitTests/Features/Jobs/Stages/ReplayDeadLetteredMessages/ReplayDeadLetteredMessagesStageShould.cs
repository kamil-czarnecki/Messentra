using Messentra.Domain;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Jobs;
using Messentra.Features.Jobs.ReplayMessages;
using Messentra.Features.Jobs.Stages.ReplayDeadLetteredMessages;
using Messentra.Infrastructure.AzureServiceBus;
using Messentra.Infrastructure.AzureServiceBus.DeadLetter;
using Messentra.UnitTests.Features.Jobs.ReplayMessages;
using Microsoft.EntityFrameworkCore;
using Moq;
using Shouldly;
using Xunit;

namespace Messentra.UnitTests.Features.Jobs.Stages.ReplayDeadLetteredMessages;

public sealed class ReplayDeadLetteredMessagesStageShould : InMemoryDbTestBase
{
    private readonly Mock<IAzureServiceBusDlqReplayer> _replayer = new();

    [Fact]
    public async Task PassSourceTargetsCapAndLockDurationToReplayer()
    {
        // Arrange
        var job = await SavedJob(CreateReplayMessagesJobCommandHandlerShould.Request([1, 2]));
        SetupResult(Result(replayed: [1, 2]));

        // Act
        await Sut().Run(job, CancellationToken.None);

        // Assert
        _replayer.Verify(x => x.Replay(
            It.IsAny<ConnectionInfo>(),
            new DlqReplaySource.Queue("orders"),
            It.Is<IReadOnlyCollection<long>>(s => s.SequenceEqual(new long[] { 1, 2 })),
            3,
            TimeSpan.FromSeconds(60),
            It.IsAny<Func<DlqReplayResult, Task>>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UseSubscriptionSource_ForTopicSubscriptionTarget()
    {
        // Arrange
        var request = CreateReplayMessagesJobCommandHandlerShould.Request([1]) with
        {
            Source = new ResourceTarget.TopicSubscription("topic", "sub", SubQueue.DeadLetter)
        };
        var job = await SavedJob(request);
        SetupResult(Result(replayed: [1]));

        // Act
        await Sut().Run(job, CancellationToken.None);

        // Assert
        _replayer.Verify(x => x.Replay(It.IsAny<ConnectionInfo>(), new DlqReplaySource.Subscription("topic", "sub"),
            It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<int>(), It.IsAny<TimeSpan>(),
            It.IsAny<Func<DlqReplayResult, Task>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CompleteWithCounts()
    {
        // Arrange
        var job = await SavedJob(CreateReplayMessagesJobCommandHandlerShould.Request([1, 2, 3, 4, 5]));
        SetupResult(new DlqReplayResult(2, 0, 1, 1, [], [1, 2], [4], Unreachable: 1));

        // Act
        await Sut().Run(job, CancellationToken.None);

        // Assert
        (job.Output!.Replayed, job.Output.Failed, job.Output.NotFound, job.Output.Unreachable, job.Output.Skipped).ShouldBe((2, 0, 1, 1, 1));
        job.Output.FirstFailure.ShouldBeNull();
        job.StageProgress.ShouldBe(new StageProgress("Replaying messages", 100));
    }

    [Fact]
    public async Task FailAfterSavingProgress_WhenSomeMessagesFailed_SoARetryReplaysThem()
    {
        // Arrange
        var job = await SavedJob(CreateReplayMessagesJobCommandHandlerShould.Request([1, 2, 3]));
        SetupResult(new DlqReplayResult(2, 1, 0, 0, [new DlqReplayFailure(3, "quota exceeded")], [1, 2]));

        // Act
        var ex = await Should.ThrowAsync<InvalidOperationException>(() => Sut().Run(job, CancellationToken.None));

        // Assert
        ex.Message.ShouldBe("1 of 3 messages failed to replay. First failure: seq 3: quota exceeded");
        DbContext.ChangeTracker.Clear();
        var saved = await DbContext.Set<ReplayMessagesJob>().SingleAsync(TestContext.Current.CancellationToken);
        (saved.Output!.Replayed, saved.Output.Failed).ShouldBe((2, 1));
        saved.Output.FirstFailure.ShouldBe("seq 3: quota exceeded");
        saved.Output.HandledSequenceNumbers.ShouldBe([1L, 2L], ignoreOrder: true);
    }

    [Fact]
    public async Task SaveProgressAfterEachCommittedBatch()
    {
        // Arrange
        var job = await SavedJob(CreateReplayMessagesJobCommandHandlerShould.Request([1, 2, 3]));
        _replayer
            .Setup(x => x.Replay(It.IsAny<ConnectionInfo>(), It.IsAny<DlqReplaySource>(), It.IsAny<IReadOnlyCollection<long>>(),
                It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<Func<DlqReplayResult, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (ConnectionInfo _, DlqReplaySource _, IReadOnlyCollection<long> _, int _, TimeSpan _, Func<DlqReplayResult, Task> onBatch, CancellationToken _) =>
            {
                await onBatch(Result(replayed: [1, 2]));
                throw new InvalidOperationException("connection dropped");
            });

        // Act
        await Should.ThrowAsync<InvalidOperationException>(() => Sut().Run(job, CancellationToken.None));

        // Assert
        DbContext.ChangeTracker.Clear();
        var saved = await DbContext.Set<ReplayMessagesJob>().SingleAsync(TestContext.Current.CancellationToken);
        saved.Output!.Replayed.ShouldBe(2);
        saved.Output.HandledSequenceNumbers.ShouldBe([1L, 2L], ignoreOrder: true);
    }

    [Fact]
    public async Task SaveCommittedProgress_EvenWhenTheJobIsBeingCancelled()
    {
        // Arrange
        var job = await SavedJob(CreateReplayMessagesJobCommandHandlerShould.Request([1, 2, 3]));
        using var cts = new CancellationTokenSource();
        _replayer
            .Setup(x => x.Replay(It.IsAny<ConnectionInfo>(), It.IsAny<DlqReplaySource>(), It.IsAny<IReadOnlyCollection<long>>(),
                It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<Func<DlqReplayResult, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (ConnectionInfo _, DlqReplaySource _, IReadOnlyCollection<long> _, int _, TimeSpan _, Func<DlqReplayResult, Task> onBatch, CancellationToken _) =>
            {
                await cts.CancelAsync();
                await onBatch(Result(replayed: [1, 2]));
                throw new OperationCanceledException(cts.Token);
            });

        // Act
        await Should.ThrowAsync<OperationCanceledException>(() => Sut().Run(job, cts.Token));

        // Assert
        DbContext.ChangeTracker.Clear();
        var saved = await DbContext.Set<ReplayMessagesJob>().SingleAsync(TestContext.Current.CancellationToken);
        saved.Output!.HandledSequenceNumbers.ShouldBe([1L, 2L], ignoreOrder: true);
    }

    [Fact]
    public async Task ContinueFromSavedProgress_WithoutCountingReplayedMessagesAsNotFound()
    {
        // Arrange
        var job = await SavedJob(CreateReplayMessagesJobCommandHandlerShould.Request([1, 2, 3]));
        job.RecordReplayProgress(new ReplayMessagesJobResponse(1, 0, 0, 0, 0, [1]));
        SetupResult(Result(replayed: [2, 3]));

        // Act
        await Sut().Run(job, CancellationToken.None);

        // Assert
        _replayer.Verify(x => x.Replay(It.IsAny<ConnectionInfo>(), It.IsAny<DlqReplaySource>(),
            It.Is<IReadOnlyCollection<long>>(s => s.SequenceEqual(new long[] { 2, 3 })),
            It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<Func<DlqReplayResult, Task>>(), It.IsAny<CancellationToken>()), Times.Once);
        (job.Output!.Replayed, job.Output.NotFound).ShouldBe((3, 0));
        job.Output.HandledSequenceNumbers.ShouldBe([1L, 2L, 3L], ignoreOrder: true);
    }

    [Fact]
    public async Task ReportProgressPercentAfterEachBatch()
    {
        // Arrange
        var job = await SavedJob(CreateReplayMessagesJobCommandHandlerShould.Request([1, 2, 3, 4]));
        var percents = new List<int>();
        _replayer
            .Setup(x => x.Replay(It.IsAny<ConnectionInfo>(), It.IsAny<DlqReplaySource>(), It.IsAny<IReadOnlyCollection<long>>(),
                It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<Func<DlqReplayResult, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (ConnectionInfo _, DlqReplaySource _, IReadOnlyCollection<long> _, int _, TimeSpan _, Func<DlqReplayResult, Task> onBatch, CancellationToken _) =>
            {
                await onBatch(Result(replayed: [1]));
                percents.Add(job.StageProgress.Progress);
                return Result(replayed: [1, 2, 3, 4]);
            });

        // Act
        await Sut().Run(job, CancellationToken.None);

        // Assert
        percents.ShouldBe([25]);
        job.StageProgress.Progress.ShouldBe(100);
    }

    private ReplayDeadLetteredMessagesStage<ReplayMessagesJob> Sut() => new(_replayer.Object, DbContext);

    private void SetupResult(DlqReplayResult result) =>
        _replayer
            .Setup(x => x.Replay(It.IsAny<ConnectionInfo>(), It.IsAny<DlqReplaySource>(), It.IsAny<IReadOnlyCollection<long>>(),
                It.IsAny<int>(), It.IsAny<TimeSpan>(), It.IsAny<Func<DlqReplayResult, Task>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private static DlqReplayResult Result(long[] replayed) => new(replayed.Length, 0, 0, 0, [], replayed);

    private async Task<ReplayMessagesJob> SavedJob(ReplayMessagesJobRequest request)
    {
        var job = new ReplayMessagesJob { Label = "replay", CreatedAt = DateTime.UtcNow, Input = request };
        await DbContext.Set<Job>().AddAsync(job, TestContext.Current.CancellationToken);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return job;
    }
}
