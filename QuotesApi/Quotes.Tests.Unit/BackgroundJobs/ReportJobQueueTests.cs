using FluentAssertions;
using Microsoft.Extensions.Options;
using QuotesApi.BackgroundJobs;
using Xunit;

namespace Quotes.Tests.Unit.BackgroundJobs;

public sealed class ReportJobQueueTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ReportJobQueue CreateQueue(int capacity) =>
        new(Options.Create(new BackgroundJobOptions { QueueCapacity = capacity }));

    [Fact]
    public async Task TryEnqueue_ThenRead_ReturnsJobsInFifoOrder()
    {
        var queue = CreateQueue(capacity: 3);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        queue.TryEnqueue(first).Should().Be(EnqueueResult.Accepted);
        queue.TryEnqueue(second).Should().Be(EnqueueResult.Accepted);
        queue.Complete();

        var read = new List<Guid>();
        await foreach (var id in queue.ReadAllAsync(Ct))
            read.Add(id);
        read.Should().Equal(first, second);
    }

    [Fact]
    public void TryEnqueue_QueueAtCapacity_ReturnsQueueFullWithoutBlocking()
    {
        var queue = CreateQueue(capacity: 2);
        queue.TryEnqueue(Guid.NewGuid());
        queue.TryEnqueue(Guid.NewGuid());

        var result = queue.TryEnqueue(Guid.NewGuid());

        result.Should().Be(EnqueueResult.QueueFull);
    }

    [Fact]
    public async Task TryEnqueue_AfterAJobIsRead_FreesCapacity()
    {
        var queue = CreateQueue(capacity: 1);
        queue.TryEnqueue(Guid.NewGuid());
        queue.TryEnqueue(Guid.NewGuid()).Should().Be(EnqueueResult.QueueFull);

        await using var reader = queue.ReadAllAsync(Ct).GetAsyncEnumerator(Ct);
        (await reader.MoveNextAsync()).Should().BeTrue();

        queue.TryEnqueue(Guid.NewGuid()).Should().Be(EnqueueResult.Accepted);
    }

    [Fact]
    public void TryEnqueue_AfterComplete_ReturnsClosed()
    {
        var queue = CreateQueue(capacity: 5);
        queue.Complete();

        queue.TryEnqueue(Guid.NewGuid()).Should().Be(EnqueueResult.Closed);
    }

    [Fact]
    public async Task Complete_WithQueuedJobs_StillLetsReaderDrainThemThenEnds()
    {
        var queue = CreateQueue(capacity: 5);
        queue.TryEnqueue(Guid.NewGuid());
        queue.TryEnqueue(Guid.NewGuid());
        queue.Complete();

        var count = 0;
        await foreach (var _ in queue.ReadAllAsync(Ct))
            count++;

        count.Should().Be(2);
    }

    [Fact]
    public void Complete_CalledTwice_DoesNotThrow()
    {
        var queue = CreateQueue(capacity: 1);
        queue.Complete();

        var act = queue.Complete;

        act.Should().NotThrow();
    }
}
