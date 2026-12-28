using FluentAssertions;
using QuotesApi.BackgroundJobs;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.BackgroundJobs;

public sealed class InMemoryReportJobStoreTests
{
    private const string Owner = "internal:1";
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
    private readonly InMemoryReportJobStore _store;

    public InMemoryReportJobStoreTests() => _store = new InMemoryReportJobStore(_clock);

    private static QuoteReport EmptyReport(DateTimeOffset at) => new(at, 0, 0, []);

    [Fact]
    public void Create_NewJob_IsQueuedWithOwnerAndCreationTime()
    {
        var job = _store.Create(Owner);

        job.Status.Should().Be(ReportJobStatus.Queued);
        job.OwnerId.Should().Be(Owner);
        job.CreatedAt.Should().Be(_clock.UtcNow);
        _store.Get(job.Id).Should().Be(job);
    }

    [Fact]
    public void Remove_ExistingJob_LeavesNoRecord()
    {
        var job = _store.Create(Owner);

        _store.Remove(job.Id).Should().BeTrue();

        _store.Get(job.Id).Should().BeNull();
    }

    [Fact]
    public void Get_UnknownId_ReturnsNull() => _store.Get(Guid.NewGuid()).Should().BeNull();

    [Fact]
    public void TryMarkRunning_QueuedJob_SetsRunningAndStartTime()
    {
        var job = _store.Create(Owner);
        _clock.Advance(TimeSpan.FromSeconds(5));

        _store.TryMarkRunning(job.Id).Should().BeTrue();

        var running = _store.Get(job.Id)!;
        running.Status.Should().Be(ReportJobStatus.Running);
        running.StartedAt.Should().Be(_clock.UtcNow);
    }

    [Fact]
    public void TryMarkRunning_UnknownOrAlreadyRunningJob_ReturnsFalse()
    {
        var job = _store.Create(Owner);
        _store.TryMarkRunning(job.Id);

        _store.TryMarkRunning(job.Id).Should().BeFalse();
        _store.TryMarkRunning(Guid.NewGuid()).Should().BeFalse();
    }

    [Fact]
    public void MarkSucceeded_RunningJob_StoresReport()
    {
        var job = _store.Create(Owner);
        _store.TryMarkRunning(job.Id);
        var report = EmptyReport(_clock.UtcNow);

        _store.MarkSucceeded(job.Id, report);

        var done = _store.Get(job.Id)!;
        done.Status.Should().Be(ReportJobStatus.Succeeded);
        done.Report.Should().Be(report);
        done.CompletedAt.Should().Be(_clock.UtcNow);
    }

    [Fact]
    public void MarkFailed_RunningJob_StoresErrorWithoutReport()
    {
        var job = _store.Create(Owner);
        _store.TryMarkRunning(job.Id);

        _store.MarkFailed(job.Id, "boom");

        var done = _store.Get(job.Id)!;
        done.Status.Should().Be(ReportJobStatus.Failed);
        done.Error.Should().Be("boom");
        done.Report.Should().BeNull();
    }

    [Fact]
    public void MarkCancelled_QueuedJob_IsCancelled()
    {
        var job = _store.Create(Owner);

        _store.MarkCancelled(job.Id, "shutdown");

        _store.Get(job.Id)!.Status.Should().Be(ReportJobStatus.Cancelled);
    }

    [Fact]
    public void Mark_AfterJobFinished_DoesNotOverwriteTheFinalState()
    {
        var job = _store.Create(Owner);
        _store.TryMarkRunning(job.Id);
        _store.MarkSucceeded(job.Id, EmptyReport(_clock.UtcNow));

        _store.MarkFailed(job.Id, "late");
        _store.MarkCancelled(job.Id, "late");

        _store.Get(job.Id)!.Status.Should().Be(ReportJobStatus.Succeeded);
    }

    [Fact]
    public void Mark_UnknownJob_DoesNotThrow()
    {
        var act = () =>
        {
            _store.MarkFailed(Guid.NewGuid(), "x");
            _store.MarkCancelled(Guid.NewGuid(), "x");
            _store.MarkSucceeded(Guid.NewGuid(), EmptyReport(_clock.UtcNow));
        };

        act.Should().NotThrow();
    }
}

internal sealed class TestClock(DateTimeOffset start) : IClock
{
    public DateTimeOffset UtcNow { get; private set; } = start;
    public void Advance(TimeSpan by) => UtcNow += by;
}
