using System.Diagnostics;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace QuotesApi.Extensions;

public static class TelemetryExtensions
{
    public const string ServiceName = "QuotesApi";

    // Absent or empty: spans are still created (so the Serilog TraceId and in-process
    // listeners keep working) but nothing is exported. appsettings.Development.json points
    // it at a local collector; the integration tests force it empty.
    public const string OtlpEndpointSetting = "OpenTelemetry:Otlp:Endpoint";

    // The application's own spans. Created once for the process, as ActivitySource is
    // designed to be; the TracerProvider subscribes to it by name.
    public static readonly ActivitySource ActivitySource = new(ServiceName);

    public static IServiceCollection AddOpenTelemetryTracing(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var otlpEndpoint = ReadOtlpEndpoint(configuration);

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(ServiceName))
            // Polly's meter ("Polly"): resilience.polly.strategy.events (retry, circuit
            // opened/closed, timeout) and attempt durations. Without this line the meter is
            // emitted but no MeterProvider listens, so nothing would reach an exporter. The
            // Azure Monitor distro, when enabled, adds the exporter to this same provider.
            .WithMetrics(metrics => metrics
                .AddMeter(HttpResilience.PollyMeterName)
                // Quote list cache counters (L1/L2 hits, misses, stampede joins, database loads).
                .AddMeter(QuotesApi.Caching.QuoteCacheMetrics.MeterName))
            .WithTracing(tracing =>
            {
                // Instrumentation defaults are kept on purpose: no request or response
                // headers, query strings redacted, no SQL parameter values, no exception
                // details. TracingTests checks the attributes that are actually emitted.
                tracing
                    .AddSource(ServiceName)
                    .AddAspNetCoreInstrumentation()
                    .AddEntityFrameworkCoreInstrumentation()
                    .AddHttpClientInstrumentation();

                // Spans are exported in batches on a background thread. If the collector
                // is down, the batch is dropped and the exporter reports it through its
                // EventSource; requests never wait for or fail because of the export.
                if (otlpEndpoint is not null)
                    tracing.AddOtlpExporter(options => options.Endpoint = otlpEndpoint);
            });

        return services;
    }

    // A misspelt endpoint stops startup instead of silently losing every trace. The
    // message never repeats the value: a URL can carry credentials.
    private static Uri? ReadOtlpEndpoint(IConfiguration configuration)
    {
        var value = configuration[OtlpEndpointSetting];
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (!Uri.TryCreate(value, UriKind.Absolute, out var endpoint)
            || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps)
            || endpoint.UserInfo.Length > 0)
        {
            throw new InvalidOperationException(
                $"{OtlpEndpointSetting} must be an absolute http or https URL without user information.");
        }

        return endpoint;
    }
}
