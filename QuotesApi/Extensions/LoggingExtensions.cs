using QuotesApi.Middleware;
using Serilog;

namespace QuotesApi.Extensions;

public static class LoggingExtensions
{
    // The LogContext property that carries the request's W3C trace id.
    public const string TraceIdProperty = "TraceId";

    // Serilog becomes the ILoggerFactory behind every ILogger<T>. Levels and sinks come
    // from the "Serilog" configuration section. ReadFrom.Services adds sinks registered
    // in DI; the integration tests use it to capture events.
    //
    // Must be registered before AddAzureMonitorExport. It first removes the framework's
    // default ILoggerProviders (console, debug, EventSource, EventLog): Serilog's console sink
    // is the only console output. writeToProviders then passes every event Serilog keeps
    // to the providers registered later, which is only the OpenTelemetry provider that
    // UseAzureMonitor adds; with Azure Monitor off there are none. Calling this after
    // AddAzureMonitorExport would remove that provider and silently stop log export.
    public static IServiceCollection AddSerilogLogging(this IServiceCollection services) =>
        services
            .AddLogging(logging => logging.ClearProviders())
            .AddSerilog(
                (provider, logger) => logger
                    .ReadFrom.Configuration(provider.GetRequiredService<IConfiguration>())
                    .ReadFrom.Services(provider)
                    .Enrich.FromLogContext(),
                // Without this, AddSerilog replaces the process-wide Log.Logger and writes
                // through it, so hosts in the same process (parallel test hosts) would share
                // one logger, and disposing any host would silence the others.
                preserveStaticLogger: true,
                writeToProviders: true);

    // Must run before ExceptionMiddleware: the completion event then reports the final
    // status code that ExceptionMiddleware wrote, and both run inside the TraceId scope.
    public static WebApplication UseCorrelatedRequestLogging(this WebApplication app)
    {
        app.UseMiddleware<TraceIdLogContextMiddleware>();

        // With preserveStaticLogger the static Log.Logger is not this host's logger, so
        // the request-logging middleware must be given the registered one.
        var logger = app.Services.GetRequiredService<Serilog.ILogger>();
        app.UseSerilogRequestLogging(options => options.Logger = logger);

        return app;
    }
}
