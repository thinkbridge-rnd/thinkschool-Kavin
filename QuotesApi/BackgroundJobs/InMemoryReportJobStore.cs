using QuotesApi.Services;

namespace QuotesApi.BackgroundJobs;

public interface IReportJobStore
{
    ReportJob Create(string ownerId);
    bool Remove(Guid id);
    ReportJob? Get(Guid id);

    // False when the job is gone or is not Queued any more, so it must not run.
    bool TryMarkRunning(Guid id);

    // Each of these changes an unfinished job only: a finished job keeps its final state.
    void MarkSucceeded(Guid id, QuoteReport report);
    void MarkFailed(Guid id, string error);
    void MarkCancelled(Guid id, string reason);
}

// Day 18 keeps jobs in memory to stay simple. Known limits (see Day18/piece1/README.md):
//   - nothing removes finished jobs, so the dictionary grows for the life of the process;
//   - jobs are lost when the process restarts;
//   - each replica has its own store, so another replica cannot see a job.
public sealed class InMemoryReportJobStore(IClock clock) : IReportJobStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, ReportJob> _jobs = [];

    // Number of records held. Not on the interface: only tests and diagnostics need it.
    public int Count
    {
        get { lock (_lock) return _jobs.Count; }
    }

    public ReportJob Create(string ownerId)
    {
        // A random GUID cannot be guessed. Ownership is still checked on every read.
        var job = new ReportJob(Guid.NewGuid(), ownerId, ReportJobStatus.Queued, clock.UtcNow);
        lock (_lock) _jobs[job.Id] = job;
        return job;
    }

    public bool Remove(Guid id)
    {
        lock (_lock) return _jobs.Remove(id);
    }

    public ReportJob? Get(Guid id)
    {
        lock (_lock) return _jobs.GetValueOrDefault(id);
    }

    public bool TryMarkRunning(Guid id)
    {
        lock (_lock)
        {
            if (!_jobs.TryGetValue(id, out var job) || job.Status != ReportJobStatus.Queued)
                return false;
            _jobs[id] = job with { Status = ReportJobStatus.Running, StartedAt = clock.UtcNow };
            return true;
        }
    }

    public void MarkSucceeded(Guid id, QuoteReport report) =>
        Finish(id, job => job with { Status = ReportJobStatus.Succeeded, Report = report });

    public void MarkFailed(Guid id, string error) =>
        Finish(id, job => job with { Status = ReportJobStatus.Failed, Error = error });

    public void MarkCancelled(Guid id, string reason) =>
        Finish(id, job => job with { Status = ReportJobStatus.Cancelled, Error = reason });

    private void Finish(Guid id, Func<ReportJob, ReportJob> change)
    {
        lock (_lock)
        {
            if (_jobs.TryGetValue(id, out var job) && !job.IsFinished)
                _jobs[id] = change(job) with { CompletedAt = clock.UtcNow };
        }
    }
}
