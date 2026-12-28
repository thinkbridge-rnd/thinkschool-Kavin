using Microsoft.Extensions.Options;

namespace QuotesApi.BackgroundJobs;

// Drains the queue, one job at a time.
//
// Shutdown, in order:
//   1. StopAsync closes the queue: new jobs are refused (the endpoint answers 503).
//   2. The loop keeps running until every queued job is done (the drain), as long as the
//      host's shutdown deadline has not passed.
//   3. If the deadline passes first, the running job is cancelled and every job still in
//      the queue is marked Cancelled without running.
//
// ExecuteAsync deliberately ignores its stoppingToken. BackgroundService cancels that token
// the moment shutdown starts, which would kill the running job at once and defeat the drain.
// Cancellation of work comes from _forcedStop instead, and only after the deadline.
public sealed class ReportWorker(
    IReportJobQueue queue,
    IReportJobStore store,
    IServiceScopeFactory scopeFactory,
    IOptions<BackgroundJobOptions> options,
    ILogger<ReportWorker> logger) : BackgroundService
{
    internal const string TimedOutMessage = "Report generation timed out.";
    internal const string FailedMessage = "Report generation failed.";
    internal const string ShutdownMessage = "The service shut down before the report finished.";

    private readonly BackgroundJobOptions _options = options.Value;
    private readonly CancellationTokenSource _forcedStop = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Ends only when the queue is completed and empty.
        await foreach (var jobId in queue.ReadAllAsync(CancellationToken.None))
            await ProcessAsync(jobId);
    }

    public override async Task StopAsync(CancellationToken shutdownDeadline)
    {
        queue.Complete();

        if (ExecuteTask is null)
            return;

        try
        {
            await ExecuteTask.WaitAsync(shutdownDeadline);
        }
        catch (OperationCanceledException) when (shutdownDeadline.IsCancellationRequested)
        {
            logger.LogWarning("Shutdown deadline reached before the report queue drained. Cancelling remaining jobs.");
            await _forcedStop.CancelAsync();

            try
            {
                await ExecuteTask.WaitAsync(_options.ForcedStopGrace);
            }
            catch (TimeoutException)
            {
                logger.LogError("A report job did not react to cancellation within {Grace}.", _options.ForcedStopGrace);
            }
        }
    }

    private async Task ProcessAsync(Guid jobId)
    {
        if (_forcedStop.IsCancellationRequested)
        {
            store.MarkCancelled(jobId, ShutdownMessage);
            return;
        }

        // False when the endpoint already removed the record (queue rejected it).
        if (!store.TryMarkRunning(jobId))
            return;

        using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(_forcedStop.Token);
        jobCts.CancelAfter(_options.JobTimeout);

        try
        {
            // A new scope per job: the DbContext lives for this job only and is then disposed.
            await using var scope = scopeFactory.CreateAsyncScope();
            var generator = scope.ServiceProvider.GetRequiredService<IQuoteReportGenerator>();
            var report = await generator.GenerateAsync(jobCts.Token);
            store.MarkSucceeded(jobId, report);
            logger.LogInformation("Report job {JobId} succeeded: {QuoteCount} quotes.", jobId, report.QuoteCount);
        }
        catch (OperationCanceledException) when (_forcedStop.IsCancellationRequested)
        {
            logger.LogWarning("Report job {JobId} was cancelled by shutdown.", jobId);
            store.MarkCancelled(jobId, ShutdownMessage);
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Report job {JobId} timed out after {Timeout}.", jobId, _options.JobTimeout);
            store.MarkFailed(jobId, TimedOutMessage);
        }
        catch (Exception ex)
        {
            // One bad job must never stop the loop. The details go to the log only; the
            // stored message is generic because exception text can hold sensitive data.
            logger.LogError(ex, "Report job {JobId} failed.", jobId);
            store.MarkFailed(jobId, FailedMessage);
        }
    }

    public override void Dispose()
    {
        _forcedStop.Dispose();
        base.Dispose();
    }
}
