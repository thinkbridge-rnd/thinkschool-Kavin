using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using System.Threading.RateLimiting;
using Polly;
using QuotesApi.Services;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Retry;
using Polly.Timeout;

namespace QuotesApi.Extensions;

// Resilience for outbound HTTP, attached to a named HttpClient.
//
// The one real outbound dependency is Entra ID's OpenID Connect metadata and JWKS, fetched
// by the JwtBearer handler. EntraMetadataHttpClient routes that fetch through a named client
// registered with this extension. Any other client opts in with
//     services.AddHttpClient("name").AddQuotesResilience();
// Operational values come from HttpResilienceOptions (appsettings and environment variables).
//
// Strategy order (outermost first). Order is behaviour, not style:
//   1. total timeout   - one budget for the whole call, backoff waits included
//   2. bulkhead        - one slot per CALL, held across its retries. Outside the retry and the
//                        breaker on purpose: a rejection then never reaches either of them, so it
//                        is neither retried (which would add load to a saturated client) nor
//                        counted as a dependency failure. QueueLimit 0 rejects immediately.
//   3. retry           - re-runs everything below it
//   4. circuit breaker - inside the retry, so every attempt (not every call) is counted
//                        and an open circuit makes the remaining retries fail fast
//   5. attempt timeout - innermost, so one hung attempt fails (and is retried) early
//                        instead of consuming the whole budget
public static class HttpResilience
{
    public const string PipelineName = "quotes-http-resilience";
    public const string LoggerCategory = "QuotesApi.HttpResilience";
    public const string PollyMeterName = "Polly";

    public static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(3);

    // Bulkhead: at most 10 calls in flight per client, none waiting. 10 is well above this
    // API's normal outbound concurrency yet far below what would exhaust sockets or memory;
    // a queue would only add latency to calls that are already slow, so overflow fails fast.
    public const int BulkheadPermitLimit = 10;
    public const int BulkheadQueueLimit = 0;

    public const int MaxRetryAttempts = 3;
    public static readonly TimeSpan InitialRetryDelay = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(5);

    // A Retry-After above this is not waited for: the response is returned to the
    // caller instead, so a server asking for a long pause cannot stall the budget.
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(5);

    public const double BreakerFailureRatio = 0.5;
    public static readonly TimeSpan BreakerSamplingDuration = TimeSpan.FromSeconds(30);

    // Default is 100 calls per window, which this API's traffic would never reach, so
    // the breaker would never act. 10 attempts in 30 s keeps a single unlucky request
    // (up to 4 attempts) from tripping it while still reacting to a real outage.
    public const int BreakerMinimumThroughput = 10;

    // Long enough for a struggling dependency to recover, short enough that the API
    // is not shut out of it for a whole minute after a blip.
    public static readonly TimeSpan BreakerBreakDuration = TimeSpan.FromSeconds(15);

    // IHttpClientFactory's own default, stated here so it is a visible, configurable choice.
    public static readonly TimeSpan HandlerLifetime = TimeSpan.FromMinutes(2);

    // Only safe methods are retried. A retried POST can create a second resource,
    // and nothing here can prove a given endpoint is idempotent.
    internal static bool IsRetryableMethod(HttpMethod method) =>
        method == HttpMethod.Get || method == HttpMethod.Head || method == HttpMethod.Options;

    // Transient, not permanent: 408/429 and a handful of 5xx. 400/401/403/404 are
    // answers, not faults, and retrying them only repeats the same failure.
    internal static bool IsTransientStatus(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests
            or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    // Caller cancellation is not listed: Polly never treats an OperationCanceledException
    // from the caller's own token as a handled failure.
    internal static bool IsTransientFailure(Outcome<HttpResponseMessage> outcome) =>
        outcome.Exception is HttpRequestException or TimeoutRejectedException
        || (outcome.Result is { } response && IsTransientStatus(response.StatusCode));

    internal static TimeSpan? ReadRetryAfter(HttpResponseMessage response, DateTimeOffset now)
    {
        RetryConditionHeaderValue? header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta) return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        if (header?.Date is { } date) return date <= now ? TimeSpan.Zero : date - now;
        return null;
    }
}

public static class HttpResilienceExtensions
{
    public static IHttpClientBuilder AddQuotesResilience(this IHttpClientBuilder builder)
    {
        string clientName = builder.Name;

        // Defaults apply when the application has not bound the section; the application
        // registers the bound, start-validated version (AddQuotesHttpResilience).
        builder.Services.AddOptions<HttpResilienceOptions>();
        builder.Services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<HttpResilienceOptions>, HttpResilienceOptionsValidator>());

        // The factory reads this when it builds a handler chain, so it can come from
        // configuration even though the client is registered before configuration is read.
        builder.Services.AddOptions<HttpClientFactoryOptions>(clientName)
            .Configure<IOptions<HttpResilienceOptions>>((factory, resilience) =>
                factory.HandlerLifetime = resilience.Value.HandlerLifetime);

        builder.AddResilienceHandler(HttpResilience.PipelineName, (pipeline, context) =>
        {
            HttpResilienceOptions settings = context.ServiceProvider
                .GetRequiredService<IOptions<HttpResilienceOptions>>().Value;
            ILogger logger = context.ServiceProvider
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger(HttpResilience.LoggerCategory);
            TimeProvider time = context.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System;

            // Polly's own telemetry logs every attempt under the "Polly" category and puts
            // the exception MESSAGE in the line, which can carry a host or address. The
            // OnRetry log below is the single, message-free retry record, so Polly's
            // logger is turned off for this pipeline (metrics are a separate channel; not checked here).
            pipeline.ConfigureTelemetry(NullLoggerFactory.Instance);

            pipeline.AddTimeout(new TimeoutStrategyOptions
            {
                Timeout = settings.TotalTimeout,
                OnTimeout = _ =>
                {
                    logger.LogError(
                        "HTTP total timeout of {TimeoutMs} ms reached for client {ClientName}",
                        settings.TotalTimeout.TotalMilliseconds, clientName);
                    return default;
                },
            });

            pipeline.AddRateLimiter(new RateLimiterStrategyOptions
            {
                // Polly owns and disposes this limiter with the pipeline.
                DefaultRateLimiterOptions = new ConcurrencyLimiterOptions
                {
                    PermitLimit = settings.BulkheadPermitLimit,
                    QueueLimit = settings.BulkheadQueueLimit,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                },
                OnRejected = _ =>
                {
                    logger.LogWarning(
                        "HTTP bulkhead rejected a call for client {ClientName}: {PermitLimit} concurrent calls already in flight",
                        clientName, settings.BulkheadPermitLimit);
                    return default;
                },
            });

            pipeline.AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = settings.MaxRetryAttempts,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = settings.UseJitter,
                Delay = settings.InitialRetryDelay,
                MaxDelay = settings.MaxRetryDelay,
                // The method comes from the pipeline context, not the response, because
                // an exception outcome has no response to read it from. No request
                // means no proof it is safe, so it is not retried.
                ShouldHandle = args => ValueTask.FromResult(
                    args.Context.GetRequestMessage() is { } request
                    && HttpResilience.IsRetryableMethod(request.Method)
                    && ShouldRetry(args.Outcome, time, settings.MaxRetryAfter)),
                DelayGenerator = args => ValueTask.FromResult(args.Outcome.Result is { } r
                    ? HttpResilience.ReadRetryAfter(r, time.GetUtcNow())
                    : null),
                OnRetry = args =>
                {
                    // Safe fields only: no URL, headers, body or exception message.
                    logger.LogWarning(
                        "HTTP retry {Attempt} of {MaxAttempts} for client {ClientName} in {DelayMs} ms after {Failure}",
                        args.AttemptNumber + 1,
                        settings.MaxRetryAttempts,
                        clientName,
                        args.RetryDelay.TotalMilliseconds,
                        args.Outcome.Result is { } r
                            ? $"HTTP {(int)r.StatusCode}"
                            : args.Outcome.Exception?.GetType().Name);
                    return default;
                },
            });

            pipeline.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
            {
                FailureRatio = settings.BreakerFailureRatio,
                SamplingDuration = settings.BreakerSamplingDuration,
                MinimumThroughput = settings.BreakerMinimumThroughput,
                BreakDuration = settings.BreakerBreakDuration,
                ShouldHandle = args => ValueTask.FromResult(HttpResilience.IsTransientFailure(args.Outcome)),
                OnOpened = args =>
                {
                    logger.LogError(
                        "HTTP circuit opened for client {ClientName} for {BreakSeconds} s",
                        clientName, args.BreakDuration.TotalSeconds);
                    return default;
                },
                OnHalfOpened = _ =>
                {
                    logger.LogWarning("HTTP circuit half-open for client {ClientName}: sending a trial request", clientName);
                    return default;
                },
                OnClosed = _ =>
                {
                    logger.LogInformation("HTTP circuit closed for client {ClientName}", clientName);
                    return default;
                },
            });

            pipeline.AddTimeout(new TimeoutStrategyOptions
            {
                Timeout = settings.AttemptTimeout,
                OnTimeout = _ =>
                {
                    logger.LogWarning(
                        "HTTP attempt timeout of {TimeoutMs} ms reached for client {ClientName}",
                        settings.AttemptTimeout.TotalMilliseconds, clientName);
                    return default;
                },
            });
        });

        return builder;
    }

    // A transient failure is retried unless the server asked for a pause longer than
    // the cap: then the response is surfaced instead of being waited out.
    private static bool ShouldRetry(Outcome<HttpResponseMessage> outcome, TimeProvider time, TimeSpan maxRetryAfter)
    {
        if (!HttpResilience.IsTransientFailure(outcome)) return false;
        if (outcome.Result is { } response
            && HttpResilience.ReadRetryAfter(response, time.GetUtcNow()) is { } wait
            && wait > maxRetryAfter)
            return false;
        return true;
    }
}
