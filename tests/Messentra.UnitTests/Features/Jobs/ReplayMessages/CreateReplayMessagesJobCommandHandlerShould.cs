using Messentra.Domain;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Jobs;
using Messentra.Features.Jobs.ReplayMessages;
using Messentra.Features.Jobs.ReplayMessages.CreateReplayMessagesJob;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace Messentra.UnitTests.Features.Jobs.ReplayMessages;

public sealed class CreateReplayMessagesJobCommandHandlerShould : InMemoryDbTestBase
{
    [Fact]
    public async Task CreateJobWithRequest()
    {
        // Arrange
        var request = Request([10, 11, 12]);
        var sut = new CreateReplayMessagesJobCommandHandler(DbContextFactory);

        // Act
        var item = await sut.Handle(new CreateReplayMessagesJobCommand(request), TestContext.Current.CancellationToken);

        // Assert
        item.Type.ShouldBe(nameof(ReplayMessagesJob));
        DbContext.ChangeTracker.Clear();
        var job = await DbContext.Set<ReplayMessagesJob>().SingleAsync(TestContext.Current.CancellationToken);
        job.Input!.SequenceNumbers.ShouldBe([10L, 11L, 12L]);
        job.Label.ShouldBe("ReplayMessagesJob-orders-CustomerCreated · Timeout");
        job.MaxRetries.ShouldBe(3);
    }

    [Fact]
    public async Task RejectEmptySequenceNumbers()
    {
        // Arrange
        var sut = new CreateReplayMessagesJobCommandHandler(DbContextFactory);

        // Act
        var act = () => sut.Handle(new CreateReplayMessagesJobCommand(Request([])), TestContext.Current.CancellationToken).AsTask();

        // Assert
        await Should.ThrowAsync<InvalidOperationException>(act);
    }

    [Fact]
    public async Task RejectNonDeadLetterSource()
    {
        // Arrange
        var sut = new CreateReplayMessagesJobCommandHandler(DbContextFactory);
        var request = Request([1]) with { Source = new ResourceTarget.Queue("orders", SubQueue.Active) };

        // Act
        var act = () => sut.Handle(new CreateReplayMessagesJobCommand(request), TestContext.Current.CancellationToken).AsTask();

        // Assert
        await Should.ThrowAsync<InvalidOperationException>(act);
    }

    internal static ReplayMessagesJobRequest Request(long[] sequenceNumbers) =>
        new(
            ConnectionConfig.CreateConnectionString("Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v"),
            new ResourceTarget.Queue("orders", SubQueue.DeadLetter),
            sequenceNumbers,
            (int)Math.Ceiling(Math.Max(1, sequenceNumbers.Length) * 1.1),
            "CustomerCreated · Timeout",
            TimeSpan.FromSeconds(60));
}
