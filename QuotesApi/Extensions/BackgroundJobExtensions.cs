using Microsoft.Extensions.Options;
using QuotesApi.BackgroundJobs;

namespace QuotesApi.Extensions;

public static class BackgroundJobExtensions
{
    public static IServiceCollection AddBackgroundJobs(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<BackgroundJobOptions>()
            .Bind(configuration.GetSection(BackgroundJobOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<BackgroundJobOptions>, BackgroundJobOptionsValidator>();

        // The host waits this long for hosted services to stop. It is the deadline that
        // ReportWorker.StopAsync receives.
        services.AddOptions<HostOptions>()
            .Configure<IOptions<BackgroundJobOptions>>((host, jobs) => host.ShutdownTimeout = jobs.Value.ShutdownTimeout);

        // Singletons: one queue and one store for the whole process.
        services.AddSingleton<IReportJobQueue, ReportJobQueue>();
        services.AddSingleton<IReportJobStore, InMemoryReportJobStore>();

        // Scoped, so it can use the scoped DbContext. Resolved from a per-job scope.
        services.AddScoped<IQuoteReportGenerator, QuoteReportGenerator>();

        services.AddHostedService<ReportWorker>();
        return services;
    }
}
