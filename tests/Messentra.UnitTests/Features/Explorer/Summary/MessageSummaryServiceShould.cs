using Mediator;
using Messentra.Features.Explorer.Messages;
using Messentra.Features.Explorer.Messages.FetchQueueMessages;
using Messentra.Features.Explorer.Summary;
using Moq;
using Shouldly;
using Xunit;
using static Messentra.UnitTests.Features.Explorer.Summary.SummaryTestData;

namespace Messentra.UnitTests.Features.Explorer.Summary;

public sealed class MessageSummaryServiceShould
{
    private readonly Mock<IMediator> _mediator = new();
    private readonly MessageSummaryStore _store = new();
    private readonly List<FetchMessagesOptions> _requests = [];
    private readonly MessageSummaryService _sut;

    public MessageSummaryServiceShould()
    {
        _sut = new MessageSummaryService(_mediator.Object, _store);
    }

    [Fact]
    public async Task PeekFromBeginningInPages_OnStartScan()
    {
        // Arrange
        SetupQueuePages(250, 250, 100);
        var node = SummaryNodes.Queue();

        // Act
        await _sut.StartScan(node, SubQueue.DeadLetter, 600);

        // Assert
        _requests.Select(r => (r.Mode, r.MessageCount, r.StartSequence, r.SubQueue)).ShouldBe([
            (FetchMode.Peek, 250, (long?)null, SubQueue.DeadLetter),
            (FetchMode.Peek, 250, 251L, SubQueue.DeadLetter),
            (FetchMode.Peek, 100, 501L, SubQueue.DeadLetter)]);
        _store.Get(MessageSummaryService.KeyFor(node, SubQueue.DeadLetter))!.Messages.Count.ShouldBe(600);
    }

    [Fact]
    public async Task ContinueAfterLastSequence_OnScanNext()
    {
        // Arrange
        SetupQueuePages(100, 50);
        var node = SummaryNodes.Queue();
        await _sut.StartScan(node, SubQueue.Active, 100);

        // Act
        await _sut.ScanNext(node, SubQueue.Active, 50);

        // Assert
        _requests[1].StartSequence.ShouldBe(101);
        _store.Get(MessageSummaryService.KeyFor(node, SubQueue.Active))!.Messages.Count.ShouldBe(150);
    }

    [Fact]
    public async Task StopWhenEntityHasNoMoreMessages()
    {
        // Arrange
        SetupQueuePages(250, 0);
        var node = SummaryNodes.Queue();
        var key = MessageSummaryService.KeyFor(node, SubQueue.DeadLetter);

        // Act
        await _sut.StartScan(node, SubQueue.DeadLetter, 1000);

        // Assert
        _requests.Count.ShouldBe(2);
        _sut.GetScanState(key).ShouldBe(new SummaryScanState(false, 1000, 250, null));
        _store.Get(key)!.Messages.Count.ShouldBe(250);
    }

    [Fact]
    public async Task KeepScanningAfterCallerGoesAway()
    {
        // Arrange
        var gate = new TaskCompletionSource<IReadOnlyCollection<ServiceBusMessage>>();
        _mediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(gate.Task));
        var node = SummaryNodes.Queue();
        var scan = _sut.StartScan(node, SubQueue.Active, 10);

        // Act
        gate.SetResult(Messages(1, 10));
        await scan;

        // Assert
        _store.Get(MessageSummaryService.KeyFor(node, SubQueue.Active))!.Messages.Count.ShouldBe(10);
    }

    [Fact]
    public async Task CancelStopsScanAndKeepsScannedMessages()
    {
        // Arrange
        var secondPage = new TaskCompletionSource<IReadOnlyCollection<ServiceBusMessage>>();
        var secondPageRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        _mediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                    return new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(Messages(1, 250));
                secondPageRequested.TrySetResult();
                return new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(secondPage.Task);
            });
        var node = SummaryNodes.Queue();
        var key = MessageSummaryService.KeyFor(node, SubQueue.Active);
        var scan = _sut.StartScan(node, SubQueue.Active, 1000);
        await secondPageRequested.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Act
        _sut.Cancel(key);
        secondPage.SetCanceled();
        await scan;

        // Assert
        _sut.GetScanState(key).IsScanning.ShouldBeFalse();
        _store.Get(key)!.Messages.Count.ShouldBe(250);
    }

    [Fact]
    public async Task IgnoreALatePageOfAReplacedScan_OnRescan()
    {
        // Arrange
        var oldScanPage = new TaskCompletionSource<IReadOnlyCollection<ServiceBusMessage>>();
        var oldScanRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        _mediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    oldScanRequested.TrySetResult();
                    return new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(oldScanPage.Task);
                }
                return new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(calls == 2 ? Messages(1, 5) : []);
            });
        var node = SummaryNodes.Queue();
        var key = MessageSummaryService.KeyFor(node, SubQueue.Active);
        var oldScan = _sut.StartScan(node, SubQueue.Active, 1000);
        await oldScanRequested.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await _sut.StartScan(node, SubQueue.Active, 5);

        // Act
        oldScanPage.SetResult(Messages(500, 50));
        await oldScan;

        // Assert
        _store.Get(key)!.Messages.Select(m => m.BrokerProperties.SequenceNumber).ShouldBe([1L, 2L, 3L, 4L, 5L]);
    }

    [Fact]
    public async Task CancelRunningScans_WhenDisposed()
    {
        // Arrange
        var fetchToken = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        _mediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Returns((IQuery<IReadOnlyCollection<ServiceBusMessage>> _, CancellationToken ct) =>
            {
                fetchToken.TrySetResult(ct);
                return new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(Task.Delay(Timeout.Infinite, ct).ContinueWith<IReadOnlyCollection<ServiceBusMessage>>(_ => [], TaskScheduler.Default));
            });
        var scan = _sut.StartScan(SummaryNodes.Queue(), SubQueue.Active, 1000);
        var token = await fetchToken.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        // Act
        _sut.Dispose();

        // Assert
        token.IsCancellationRequested.ShouldBeTrue();
        await scan.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task NotDuplicateMessages_WhenPagesOverlap()
    {
        // Arrange
        _mediator
            .SetupSequence(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(Messages(1, 250)))
            .Returns(new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(Messages(200, 50)));
        var node = SummaryNodes.Queue();

        // Act
        await _sut.StartScan(node, SubQueue.Active, 300);

        // Assert
        var sequences = _store.Get(MessageSummaryService.KeyFor(node, SubQueue.Active))!.Messages.Select(m => m.BrokerProperties.SequenceNumber).ToList();
        sequences.Count.ShouldBe(sequences.Distinct().Count());
    }

    [Fact]
    public async Task ReportErrorInScanState()
    {
        // Arrange
        _mediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));
        var node = SummaryNodes.Queue();

        // Act
        await _sut.StartScan(node, SubQueue.Active, 100);

        // Assert
        var state = _sut.GetScanState(MessageSummaryService.KeyFor(node, SubQueue.Active));
        state.IsScanning.ShouldBeFalse();
        state.Error.ShouldBe("boom");
    }

    [Fact]
    public void RememberGroupingFieldsPerKey()
    {
        // Arrange
        var key = MessageSummaryService.KeyFor(SummaryNodes.Queue(), SubQueue.DeadLetter);
        var other = MessageSummaryService.KeyFor(SummaryNodes.Queue("other"), SubQueue.DeadLetter);
        var field = new SummaryField(Messentra.Features.Explorer.MessageGrid.ColumnSource.AppProperty, "PayloadTypeId");

        // Act
        _sut.SetFields(key, [field]);

        // Assert
        _sut.GetFields(key).ShouldBe([field]);
        _sut.GetFields(other).ShouldBeEmpty();
    }

    [Fact]
    public async Task DropOtherResourcesSummariesAndCancelTheirScans_WhenKeepingOnlyOneResource()
    {
        // Arrange
        var gate = new TaskCompletionSource<IReadOnlyCollection<ServiceBusMessage>>();
        _mediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(gate.Task));
        var other = SummaryNodes.Queue("other");
        var selected = SummaryNodes.Queue("selected");
        var otherKey = MessageSummaryService.KeyFor(other, SubQueue.DeadLetter);
        var scan = _sut.StartScan(other, SubQueue.DeadLetter, 100);

        // Act
        _sut.KeepOnlyResource(selected);
        gate.SetResult(Messages(1, 10));
        await scan;

        // Assert
        _store.Get(otherKey).ShouldBeNull();
        _sut.GetScanState(otherKey).IsScanning.ShouldBeFalse();
    }

    private void SetupQueuePages(params int[] pageSizes)
    {
        long next;
        var pages = new Queue<IReadOnlyCollection<ServiceBusMessage>>();
        next = 1;
        foreach (var size in pageSizes)
        {
            pages.Enqueue(Messages(next, size));
            next += size;
        }

        _mediator
            .Setup(x => x.Send(It.IsAny<FetchQueueMessagesQuery>(), It.IsAny<CancellationToken>()))
            .Callback<IQuery<IReadOnlyCollection<ServiceBusMessage>>, CancellationToken>((q, _) => _requests.Add(((FetchQueueMessagesQuery)q).Options))
            .Returns(() => new ValueTask<IReadOnlyCollection<ServiceBusMessage>>(pages.Count > 0 ? pages.Dequeue() : []));
    }

    private static IReadOnlyCollection<ServiceBusMessage> Messages(long from, int count) =>
        Enumerable.Range(0, count)
            .Select(i => new ServiceBusMessage(
                new MessageDto(MessageBody.FromText("{}"), Broker(from + i), new Dictionary<string, object>()),
                new Mock<IServiceBusMessageContext>().Object))
            .ToList();
}
