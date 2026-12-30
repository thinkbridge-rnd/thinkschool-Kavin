using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuotesApi.Messaging;
using QuotesApi.Data;
using QuotesApi.Repositories;
using QuotesApi.Services;

namespace QuotesApi.Extensions;

public static class InfrastructureExtensions
{
    public const string ProviderSetting = "Database:Provider";
    public const string SqliteProvider = "Sqlite";
    public const string SqlServerProvider = "SqlServer";

    private static readonly string[] SqlServerSystemDatabases = ["master", "model", "msdb", "tempdb"];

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
            ValidateSqlServerConnectionString(connectionString);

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

        services.AddScoped<ICollectionService, CollectionService>();
        services.AddScoped<IQuoteRepository, QuoteRepository>();
        services.AddScoped<ICollectionRepository, CollectionRepository>();
        // Transient: stateless (holds only the scoped repository), so a new instance per
        // resolution is cheap and safe. Resolved from the request scope, never the root.
        services.AddTransient<QuoteCreationService>();
        services.AddSingleton<IClock, SystemClock>();
        // Default for QuoteCreationService; AddQuoteMessaging overrides it when messaging is enabled.
        services.TryAddSingleton<IQuoteEventPublisher, NoOpQuoteEventPublisher>();
        services.TryAddSingleton(new QuotesApi.Messaging.Outbox.OutboxWriteSetting(false));

        // MediatR 12.5.0 (Apache-2.0). Handlers in this assembly only; no pipeline behaviors.
        services.AddMediatR(config => config.RegisterServicesFromAssemblyContaining<Program>());

        services.AddProblemDetails();

        return services;
    }

    // The startup migration creates the named database and its tables, so the name must be
    // explicit and must not be a system database (migrating into master would put the
    // API's tables there). The string is only parsed here; UseSqlServer gets it unchanged,
    // so every other option is kept. Messages never repeat the string: it may hold a
    // password.
    private static void ValidateSqlServerConnectionString(string connectionString)
    {
        string database;
        try
        {
            database = new SqlConnectionStringBuilder(connectionString).InitialCatalog.Trim();
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or KeyNotFoundException)
        {
            // The parser's message can quote part of the string, so it is not passed on.
            throw new InvalidOperationException(
                "ConnectionStrings:DefaultConnection is not a valid SQL Server connection string.");
        }

        if (database.Length == 0)
            throw new InvalidOperationException(
                "ConnectionStrings:DefaultConnection must name the database (Database or Initial Catalog).");

        if (SqlServerSystemDatabases.Contains(database, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"ConnectionStrings:DefaultConnection must not use the SQL Server system database '{database}'.");
    }
}
