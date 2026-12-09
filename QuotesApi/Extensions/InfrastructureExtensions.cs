using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Repositories;
using QuotesApi.Services;

namespace QuotesApi.Extensions;

public static class InfrastructureExtensions
{
    public const string ProviderSetting = "Database:Provider";
    public const string SqliteProvider = "Sqlite";
    public const string SqlServerProvider = "SqlServer";

    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection");

        // Database:Provider is absent in appsettings.json, so SQLite stays the default.
        // A misspelt value stops startup instead of silently falling back to SQLite.
        var provider = configuration[ProviderSetting];
        if (string.IsNullOrWhiteSpace(provider) ||
            string.Equals(provider, SqliteProvider, StringComparison.OrdinalIgnoreCase))
        {
            services.AddDbContext<QuoteDbContext>(options =>
                options.UseSqlite(connectionString ?? "Data Source=quotes.db"));
        }
        else if (string.Equals(provider, SqlServerProvider, StringComparison.OrdinalIgnoreCase))
        {
            // No fallback: a SQLite file name is not a SQL Server connection string.
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new InvalidOperationException(
                    $"ConnectionStrings:DefaultConnection is required when {ProviderSetting} is {SqlServerProvider}.");

            // Repositories depend on QuoteDbContext; SqlServerQuoteDbContext supplies the
            // SQL Server migrations. No EnableRetryOnFailure: the retrying execution
            // strategy rejects the explicit transactions used for refresh tokens.
            services.AddDbContext<QuoteDbContext, SqlServerQuoteDbContext>(options =>
                options.UseSqlServer(connectionString));
        }
        else
        {
            throw new InvalidOperationException(
                $"{ProviderSetting} must be '{SqliteProvider}' or '{SqlServerProvider}'.");
        }

        services.AddTransient<AddCollectionItemEndpoint>();
        services.AddScoped<IQuoteRepository, QuoteRepository>();
        services.AddScoped<ICollectionRepository, CollectionRepository>();
        services.AddSingleton<IClock, SystemClock>();

        services.AddProblemDetails();

        return services;
    }
}
