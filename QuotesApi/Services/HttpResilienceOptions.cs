using Microsoft.Extensions.Options;
using QuotesApi.Extensions;

namespace QuotesApi.Services;

// Bound from "HttpResilience" (environment variables: HttpResilience__MaxRetryAttempts, ...).
// Durations are TimeSpans, written "hh:mm:ss[.fff]", for example "00:00:00.500".
// The defaults are the assessed policy; the constants live in HttpResilience so the
// pipeline and the tests share one source.
public sealed class HttpResilienceOptions
{
    public const string SectionName = "HttpResilience";

    // Bulkhead (concurrency limit): calls in flight per client, and how many may wait for a slot.
    public int BulkheadPermitLimit { get; set; } = HttpResilience.BulkheadPermitLimit;
    public int BulkheadQueueLimit { get; set; } = HttpResilience.BulkheadQueueLimit;

    // Retry.
    public int MaxRetryAttempts { get; set; } = HttpResilience.MaxRetryAttempts;
    public TimeSpan InitialRetryDelay { get; set; } = HttpResilience.InitialRetryDelay;
    public TimeSpan MaxRetryDelay { get; set; } = HttpResilience.MaxRetryDelay;
    public bool UseJitter { get; set; } = true;

    // A Retry-After above this is not waited for: the response goes back to the caller.
    public TimeSpan MaxRetryAfter { get; set; } = HttpResilience.MaxRetryAfter;

    // Circuit breaker.
    public double BreakerFailureRatio { get; set; } = HttpResilience.BreakerFailureRatio;
    public TimeSpan BreakerSamplingDuration { get; set; } = HttpResilience.BreakerSamplingDuration;
    public int BreakerMinimumThroughput { get; set; } = HttpResilience.BreakerMinimumThroughput;
    public TimeSpan BreakerBreakDuration { get; set; } = HttpResilience.BreakerBreakDuration;

    // Timeouts: the total budget covers every attempt and every backoff wait.
    public TimeSpan TotalTimeout { get; set; } = HttpResilience.TotalTimeout;
    public TimeSpan AttemptTimeout { get; set; } = HttpResilience.AttemptTimeout;

    // How long IHttpClientFactory reuses one handler chain (and so its connections)
    // before a new one is built. This is what lets DNS changes take effect.
    public TimeSpan HandlerLifetime { get; set; } = HttpResilience.HandlerLifetime;
}

// Polly itself throws at the first use when a value is out of range, which would be a
// runtime failure on the first authentication request. Checking at startup stops the
// application before it serves traffic. Messages name the setting, never a value that
// could be a secret (none are).
public sealed class HttpResilienceOptionsValidator : IValidateOptions<HttpResilienceOptions>
{
    // Polly's own lower bound for sampling and break durations.
    private static readonly TimeSpan PollyMinimumDuration = TimeSpan.FromMilliseconds(500);
    public const int MaxRetryAttemptsLimit = 10;
    internal static readonly TimeSpan MinHandlerLifetime = TimeSpan.FromSeconds(1);

    public ValidateOptionsResult Validate(string? name, HttpResilienceOptions o)
    {
        var errors = new List<string>();
        string section = HttpResilienceOptions.SectionName;

        // Polly rejects 0, so "no retries" is not a setting; it fails at startup here instead.
        if (o.MaxRetryAttempts is < 1 or > MaxRetryAttemptsLimit)
            errors.Add($"{section}:MaxRetryAttempts must be between 1 and {MaxRetryAttemptsLimit}.");

        if (o.InitialRetryDelay <= TimeSpan.Zero)
            errors.Add($"{section}:InitialRetryDelay must be greater than zero.");
        if (o.MaxRetryDelay < o.InitialRetryDelay)
            errors.Add($"{section}:MaxRetryDelay must not be shorter than InitialRetryDelay.");
        if (o.MaxRetryAfter < TimeSpan.Zero)
            errors.Add($"{section}:MaxRetryAfter must not be negative.");

        // 0 would never open and 1 would open on a single failure sample; NaN fails both.
        if (!(o.BreakerFailureRatio > 0 && o.BreakerFailureRatio <= 1))
            errors.Add($"{section}:BreakerFailureRatio must be greater than 0 and at most 1.");
        if (o.BreakerSamplingDuration < PollyMinimumDuration)
            errors.Add($"{section}:BreakerSamplingDuration must be at least 500 ms.");
        if (o.BreakerBreakDuration < PollyMinimumDuration)
            errors.Add($"{section}:BreakerBreakDuration must be at least 500 ms.");
        if (o.BreakerMinimumThroughput < 2)
            errors.Add($"{section}:BreakerMinimumThroughput must be at least 2.");

        if (o.BulkheadPermitLimit < 1)
            errors.Add($"{section}:BulkheadPermitLimit must be at least 1.");
        if (o.BulkheadQueueLimit < 0)
            errors.Add($"{section}:BulkheadQueueLimit must not be negative.");

        if (o.AttemptTimeout <= TimeSpan.Zero)
            errors.Add($"{section}:AttemptTimeout must be greater than zero.");
        if (o.TotalTimeout <= TimeSpan.Zero)
            errors.Add($"{section}:TotalTimeout must be greater than zero.");
        // Incompatible: an attempt allowed longer than the whole budget can never finish
        // by its own timeout, so the attempt timeout would be dead configuration.
        if (o.AttemptTimeout > TimeSpan.Zero && o.TotalTimeout > TimeSpan.Zero && o.AttemptTimeout >= o.TotalTimeout)
            errors.Add($"{section}:AttemptTimeout must be shorter than TotalTimeout.");

        if (o.HandlerLifetime < MinHandlerLifetime)
            errors.Add($"{section}:HandlerLifetime must be at least 1 second.");

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
