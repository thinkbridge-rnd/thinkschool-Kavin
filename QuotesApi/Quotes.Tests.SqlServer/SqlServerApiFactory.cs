using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Serilog.Core;
using Azure.Security.KeyVault.Secrets;
using OpenTelemetry.Trace;
using Quotes.Tests.Integration;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.SqlServer;

// The real API in memory, on its own new database in the shared SQL Server container.
// Only configuration selects SQL Server (Database:Provider and the connection string),
// so the production registration in InfrastructureExtensions runs unchanged; the
// startup migration then creates the database and applies the SQL Server migrations.
// Not shared between tests: each test creates one and disposes it.
internal sealed class SqlServerApiFactory : WebApplicationFactory<Program>
{
    public const string Issuer = "quotes-api-sqlserver-tests";
    public const string Audience = "quotes-api-sqlserver-tests-clients";

    private readonly SqlServerContainerFixture _sqlServer;
    private readonly string _signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

    public SqlServerApiFactory(SqlServerContainerFixture sqlServer)
    {
        _sqlServer = sqlServer;
        DatabaseName = SqlServerContainerFixture.NewDatabaseName();
    }

    public string DatabaseName { get; }

    private string ConnectionString => CommandTimeoutSeconds is { } seconds
        ? $"{_sqlServer.ConnectionStringFor(DatabaseName).TrimEnd(';')};Command Timeout={seconds}"
        : _sqlServer.ConnectionStringFor(DatabaseName);

    // Sub-millisecond on purpose: SQL Server's datetimeoffset(7) must keep all 7 digits.
    public FakeClock Clock { get; } = new(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero).AddTicks(1_234_567));

    public ConcurrentSaveGate SaveGate { get; } = new();

    public CommitFailureInjector CommitFailure { get; } = new();

    // Fails every command with a given exception while armed, before it reaches the database.
    public DatabaseFailureInjector DatabaseFailure { get; } = new();

    // Every Serilog event the host writes, for tests of what the app logged.
    public CapturingLogSink Logs { get; } = new();

    // True maps the profiling report endpoint (off by default).
    public bool EnableProfilingReport { get; init; }

    // Counts every command that reaches the database through this host's DbContext.
    public CommandCounter Commands { get; } = new();

    // Set by tests that need a real SQL Server command timeout through the API; null keeps
    // the SqlClient default (30 s).
    public int? CommandTimeoutSeconds { get; init; }

    // Set by telemetry tests: turns Azure Monitor on with this fake Key Vault client, so no
    // test reads a real vault.
    public SecretClient? AzureMonitorSecrets { get; init; }

    // True adds Spans to this host's TracerProvider.
    public bool CollectSpans { get; init; }
    public SpanCollector Spans { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Not Development: the development user seed must never run in tests.
        builder.UseEnvironment("Testing");

        // Host settings, visible to AddInfrastructure when Program registers services.
        builder.UseSetting(InfrastructureExtensions.ProviderSetting, InfrastructureExtensions.SqlServerProvider);
        builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);

        if (EnableProfilingReport)
            builder.UseSetting(ProfilingEndpointExtensions.EnableSlowReportSetting, "true");

        // Telemetry is off unless a test turns it on: no OTLP export and no Azure Monitor,
        // whatever the developer's environment variables say.
        builder.UseSetting(TelemetryExtensions.OtlpEndpointSetting, string.Empty);
        builder.UseSetting(AzureMonitorExtensions.EnabledSetting, AzureMonitorSecrets is null ? "false" : "true");
        if (AzureMonitorSecrets is not null)
        {
            builder.UseSetting(AzureMonitorExtensions.KeyVaultUriSetting, "https://kv-tests.vault.azure.net/");
            builder.UseSetting(AzureMonitorExtensions.SecretNameSetting, "appinsights-connection-string");
        }

        builder.ConfigureAppConfiguration((_, config) =>
        {
            RemoveMachineSpecificSources(config);
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = Issuer,
                ["Jwt:Audience"] = Audience,
                ["Jwt:AccessTokenMinutes"] = "15",
                ["Jwt:SigningKey"] = _signingKey,
                // Entra authentication does not touch the database; SQLite tests cover it.
                ["EntraId:Enabled"] = "false"
            });
        });

        builder.ConfigureTestServices(services =>
        {
            // AddSerilogLogging's ReadFrom.Services adds this sink to the host's logger.
            services.AddSingleton<ILogEventSink>(Logs);

            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(Clock);

            if (AzureMonitorSecrets is not null)
            {
                services.RemoveAll<SecretClient>();
                services.AddSingleton(AzureMonitorSecrets);
            }

            if (CollectSpans)
                services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddProcessor(Spans));

            // Adds interceptors to the production options instead of replacing them:
            // UseSqlServer and the SQL Server migrations stay as configured by the API.
            services.ConfigureDbContext<SqlServerQuoteDbContext>(options =>
                options.AddInterceptors(SaveGate, CommitFailure, DatabaseFailure, Commands));
        });
    }

    // Same rule as QuotesApiFactory: User Secrets and unprefixed environment variables
    // must not change the test configuration.
    private static void RemoveMachineSpecificSources(IConfigurationBuilder config)
    {
        var machineSpecific = config.Sources
            .Where(source => source is JsonConfigurationSource { Path: "secrets.json" }
                || source is EnvironmentVariablesConfigurationSource { Prefix: null or "" })
            .ToList();

        foreach (var source in machineSpecific)
            config.Sources.Remove(source);
    }

    // Each test seeds its own users. Work factor 4 keeps BCrypt fast; the login code
    // reads the factor from the hash, so production verification is unchanged.
    public async Task<User> CreateUserAsync(string email, string password, CancellationToken ct)
    {
        await using var scope = Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var user = new User(email, BCrypt.Net.BCrypt.HashPassword(password, 4));
        await users.AddAsync(user, ct);
        return user;
    }

    public async Task<LoginResponse> LoginAsync(HttpClient client, string email, string password, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password), ct);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Test login failed with {(int)response.StatusCode}.");

        return await response.Content.ReadFromJsonAsync<LoginResponse>(ct)
            ?? throw new InvalidOperationException("Test login returned no body.");
    }

    // A new user with a random password, logged in through the real POST /api/auth/login.
    public async Task<HttpClient> CreateAuthenticatedClientAsync(string email, CancellationToken ct)
    {
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
        await CreateUserAsync(email, password, ct);

        var client = CreateClient();
        var login = await LoginAsync(client, email, password, ct);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        return client;
    }

    public async Task<T> WithDbContextAsync<T>(Func<QuoteDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<QuoteDbContext>());
    }

    public override async ValueTask DisposeAsync()
    {
        try
        {
            // Host first: it owns the DbContexts and their pooled connections.
            await base.DisposeAsync();
        }
        finally
        {
            // Also runs when startup or the migration failed. Bounded, and not tied to
            // the test's token, so a cancelled test still cleans up.
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            await _sqlServer.DropDatabaseAsync(DatabaseName, timeout.Token);
        }
    }
}
