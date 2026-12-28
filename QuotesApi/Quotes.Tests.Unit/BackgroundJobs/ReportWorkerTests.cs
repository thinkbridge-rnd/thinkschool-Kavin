using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuotesApi.BackgroundJobs;
using Xunit;

namespace Quotes.Tests.Unit.BackgroundJobs;

// No sleeps for ordering: shutdown tests wait on a TaskCompletionSource or a
// CancellationToken that the test controls, so they are deterministic. WaitUntilAsync only
// polls in-memory state, with a hard upper bound.
public sealed class ReportWorkerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Worker_QueuedJob_IsProcessedAndStoresTheReport()
    {
        var h = new Harness();
        await h.Worker.StartAsync(Ct);
        var id = h.Enqueue();

        await h.WaitUntilAsync(id, ReportJobStatus.Succeeded);

        h.Store.Get(id)!.Report.Should().NotBeNull();
        await h.Worker.StopAsync(Ct);
    }

    [Fact]
    public async Task Worker_EachJob_GetsItsOwnDiServiceScopeThatIsDisposed()
    {
        var h = new Harness();
        await h.Worker.StartAsync(Ct);
        var first = h.Enqueue();
        var second = h.Enqueue();
        await h.WaitUntilAsync(first, ReportJobStatus.Succeeded);
        await h.WaitUntilAsync(second, ReportJobStatus.Succeeded);
        await h.Worker.StopAsync(Ct);

        h.Script.ScopeIds.Should().HaveCount(2).And.OnlyHaveUniqueItems();
        h.Script.DisposedScopeIds.Should().BeEquivalentTo(h.Script.ScopeIds);
    }

    [Fact]
    public async Task Worker_OneJobFails_MarksItFailedAndStillProcessesTheNextJob()
    {
        var h = new Harness();
        h.Script.FailNext(new InvalidOperationException("secret connection detail"));
        await h.Worker.StartAsync(Ct);
        var failing = h.Enqueue();
        var healthy = h.Enqueue();

        await h.WaitUntilAsync(failing, ReportJobStatus.Failed);
        await h.WaitUntilAsync(healthy, ReportJobStatus.Succeeded);

        // The stored error is generic: exception text can hold sensitive details.
        h.Store.Get(failing)!.Error.Should().NotContain("secret");
        await h.Worker.StopAsync(Ct);
    }

    [Fact]
    public async Task Worker_JobExceedsTimeout_IsFailedNotCancelled()
    {
        var h = new Harness(new BackgroundJobOptions { JobTimeout = TimeSpan.FromMilliseconds(50) });
        h.Script.BlockUntilCancelled();
        await h.Worker.StartAsync(Ct);
        var id = h.Enqueue();

        await h.WaitUntilAsync(id, ReportJobStatus.Failed);

        h.Store.Get(id)!.Error.Should().Contain("timed out");
        await h.Worker.StopAsync(Ct);
    }

    [Fact]
    public async Task Worker_JobRemovedBeforeItRuns_IsSkippedAndTheLoopContinues()
    {
        // The endpoint removes the record when the queue rejects it. A record that is gone
        // must never stop the loop.
        var h = new Harness();
        var orphan = h.Store.Create(Harness.Owner);
        h.Queue.TryEnqueue(orphan.Id);
        h.Store.Remove(orphan.Id);
        await h.Worker.StartAsync(Ct);
        var next = h.Enqueue();

        await h.WaitUntilAsync(next, ReportJobStatus.Succeeded);

        await h.Worker.StopAsync(Ct);
    }

    [Fact]
    public async Task StopAsync_JobsStillQueued_DrainsAllOfThemBeforeStopping()
    {
        var h = new Harness();
        h.Script.HoldJobs();
        await h.Worker.StartAsync(Ct);
        var ids = new[] { h.Enqueue(), h.Enqueue(), h.Enqueue() };
        await h.Script.FirstJobStarted.WaitAsync(Bound, Ct);

        using var deadline = new CancellationTokenSource(); // never fires in this test
        var stop = h.Worker.StopAsync(deadline.Token);

        // Shutdown has begun, but it waits for the work: nothing is cancelled yet,
        // and no new job is accepted.
        stop.IsCompleted.Should().BeFalse();
        h.Queue.TryEnqueue(Guid.NewGuid()).Should().Be(EnqueueResult.Closed);

        h.Script.ReleaseJobs();
        await stop.WaitAsync(Bound, Ct);

        ids.Select(id => h.Store.Get(id)!.Status).Should().OnlyContain(s => s == ReportJobStatus.Succeeded);
    }

    [Fact]
    public async Task StopAsync_DeadlineExpires_CancelsRunningJobAndMarksQueuedJobsCancelled()
    {
        var h = new Harness();
        h.Script.BlockUntilCancelled();
        await h.Worker.StartAsync(Ct);
        var running = h.Enqueue();
        var queued1 = h.Enqueue();
        var queued2 = h.Enqueue();
        await h.Script.FirstJobStarted.WaitAsync(Bound, Ct);

        using var deadline = new CancellationTokenSource();
        var stop = h.Worker.StopAsync(deadline.Token);
        stop.IsCompleted.Should().BeFalse();

        deadline.Cancel(); // the shutdown deadline "expires" exactly when the test says so
        await stop.WaitAsync(Bound, Ct);

        new[] { running, queued1, queued2 }
            .Select(id => h.Store.Get(id)!.Status)
            .Should().OnlyContain(s => s == ReportJobStatus.Cancelled);
    }

    [Fact]
    public async Task StopAsync_JobIgnoresCancellation_ReturnsAfterTheForcedStopGrace()
    {
        var h = new Harness(new BackgroundJobOptions { ForcedStopGrace = TimeSpan.FromMilliseconds(100) });
        h.Script.IgnoreCancellation();
        await h.Worker.StartAsync(Ct);
        h.Enqueue();
        await h.Script.FirstJobStarted.WaitAsync(Bound, Ct);

        using var deadline = new CancellationTokenSource();
        deadline.Cancel();
        await h.Worker.StopAsync(deadline.Token).WaitAsync(Bound, Ct); // bounded: does not hang

        h.Script.ReleaseJobs(); // let the stuck job end so no task is left behind
    }

    [Fact]
    public async Task StopAsync_NothingQueued_CompletesImmediately()
    {
        var h = new Harness();
        await h.Worker.StartAsync(Ct);

        await h.Worker.StopAsync(Ct).WaitAsync(Bound, Ct);
    }

    private sealed class Harness
    {
        public const string Owner = "internal:1";

        public Harness(BackgroundJobOptions? options = null)
        {
            options ??= new BackgroundJobOptions();
            Store = new InMemoryReportJobStore(new TestClock(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)));
            Queue = new ReportJobQueue(Options.Create(options));

            var services = new ServiceCollection();
            services.AddScoped<ScopeMarker>();
            services.AddScoped<IQuoteReportGenerator>(sp => new ScopedGenerator(Script, sp.GetRequiredService<ScopeMarker>()));
            Provider = services.BuildServiceProvider();

            Worker = new ReportWorker(
                Queue, Store, Provider.GetRequiredService<IServiceScopeFactory>(),
                Options.Create(options), NullLogger<ReportWorker>.Instance);
        }

        public InMemoryReportJobStore Store { get; }
        public ReportJobQueue Queue { get; }
        public ScriptedBehaviour Script { get; } = new();
        public ServiceProvider Provider { get; }
        public ReportWorker Worker { get; }

        public Guid Enqueue()
        {
            var job = Store.Create(Owner);
            Queue.TryEnqueue(job.Id).Should().Be(EnqueueResult.Accepted);
            return job.Id;
        }

        public async Task WaitUntilAsync(Guid id, ReportJobStatus status)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            cts.CancelAfter(Bound);
            while (Store.Get(id)!.Status != status)
                await Task.Delay(TimeSpan.FromMilliseconds(5), cts.Token);
        }
    }

    private sealed class ScopeMarker : IDisposable
    {
        public Guid Id { get; } = Guid.NewGuid();
        public void Dispose() { }
    }

    // Resolved from each job's scope; forwards to the shared scripted behaviour.
    private sealed class ScopedGenerator(ScriptedBehaviour script, ScopeMarker scope) : IQuoteReportGenerator, IDisposable
    {
        public Task<QuoteReport> GenerateAsync(CancellationToken ct) => script.RunAsync(scope.Id, ct);
        public void Dispose() => script.RecordDisposed(scope.Id);
    }

    private sealed class ScriptedBehaviour
    {
        private enum Mode { Immediate, Hold, BlockUntilCancelled, IgnoreCancellation }

        private readonly Lock _lock = new();
        private readonly List<Guid> _scopeIds = [];
        private readonly List<Guid> _disposedIds = [];
        private readonly TaskCompletionSource _firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Exception? _failNext;
        private volatile Mode _mode = Mode.Immediate;

        public Task FirstJobStarted => _firstStarted.Task;
        public IReadOnlyList<Guid> ScopeIds { get { lock (_lock) return [.. _scopeIds]; } }
        public IReadOnlyList<Guid> DisposedScopeIds { get { lock (_lock) return [.. _disposedIds]; } }

        public void FailNext(Exception ex) => _failNext = ex;
        public void HoldJobs() => _mode = Mode.Hold;
        public void BlockUntilCancelled() => _mode = Mode.BlockUntilCancelled;
        public void IgnoreCancellation() => _mode = Mode.IgnoreCancellation;
        public void ReleaseJobs() => _release.TrySetResult();
        public void RecordDisposed(Guid id) { lock (_lock) _disposedIds.Add(id); }

        public async Task<QuoteReport> RunAsync(Guid scopeId, CancellationToken ct)
        {
            lock (_lock) _scopeIds.Add(scopeId);
            _firstStarted.TrySetResult();

            var failure = Interlocked.Exchange(ref _failNext, null);
            if (failure is not null)
                throw failure;

            switch (_mode)
            {
                case Mode.Hold:
                case Mode.IgnoreCancellation: // waits on the release signal only, never on ct
                    await _release.Task;
                    break;
                case Mode.BlockUntilCancelled:
                    await Task.Delay(Timeout.Infinite, ct);
                    break;
            }

            return new QuoteReport(DateTimeOffset.UnixEpoch, 0, 0, []);
        }
    }
}
