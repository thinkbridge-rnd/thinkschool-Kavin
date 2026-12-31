using Microsoft.Extensions.Options;

namespace QuotesApi.BackgroundJobs;

// Bound from "BackgroundJobs" (environment variables: BackgroundJobs__QueueCapacity, ...).
public sealed class BackgroundJobOptions
{
    public const string SectionName = "BackgroundJobs";

    // Jobs waiting in memory. A full queue rejects new jobs (503) instead of growing without limit.
    public int QueueCapacity { get; set; } = 100;

    // Longest a single report may run. A longer job is stopped and marked Failed.
    public TimeSpan JobTimeout { get; set; } = TimeSpan.FromMinutes(2);

    // How long the host waits for the queue to drain on shutdown. When it expires, the
    // running job is cancelled and the jobs still waiting are marked Cancelled.
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(30);

    // After the deadline cancels a job, the worker waits this long for it to react.
    // A job that ignores cancellation cannot hold the shutdown forever.
    public TimeSpan ForcedStopGrace { get; set; } = TimeSpan.FromSeconds(5);
}

public sealed class BackgroundJobOptionsValidator : IValidateOptions<BackgroundJobOptions>
{
    private const int MaxQueueCapacity = 10_000;

    public ValidateOptionsResult Validate(string? name, BackgroundJobOptions options)
    {
        var errors = new List<string>();
        if (options.QueueCapacity is < 1 or > MaxQueueCapacity)
            errors.Add($"{BackgroundJobOptions.SectionName}:QueueCapacity must be between 1 and {MaxQueueCapacity}.");
        if (options.JobTimeout <= TimeSpan.Zero)
            errors.Add($"{BackgroundJobOptions.SectionName}:JobTimeout must be greater than zero.");
        if (options.ShutdownTimeout <= TimeSpan.Zero)
            errors.Add($"{BackgroundJobOptions.SectionName}:ShutdownTimeout must be greater than zero.");
        if (options.ForcedStopGrace <= TimeSpan.Zero)
            errors.Add($"{BackgroundJobOptions.SectionName}:ForcedStopGrace must be greater than zero.");

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
