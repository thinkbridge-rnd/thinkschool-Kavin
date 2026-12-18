using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Azure.Security.KeyVault.Secrets;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;
using Serilog.Core;
using Xunit;
using Xunit.v3;

namespace Quotes.Tests.Integration;

// Program is the API's top-level-statements entry point; the .NET 10 Web SDK makes it public.
internal sealed class QuotesApiFactory : WebApplicationFactory<Program>
{
    public const string Issuer = "quotes-api-tests";
    public const string Audience = "quotes-api-tests-clients";
    public const string TestUserEmail = "tester@example.test";

    // A made-up Entra tenant and API app registration. Not real IDs.
    public const string EntraTenantId = "0d1e2f3a-4b5c-4d6e-8f70-112233445566";
    public const string EntraClientId = "9a8b7c6d-5e4f-4a3b-9c2d-1e0f99887766";
    public const string EntraIssuer = $"https://login.microsoftonline.com/{EntraTenantId}/v2.0";
    public const string EntraKeyId = "test-entra-signing-key";

    // The client app ("azp") that TestJwt.CreateEntra uses by default. Allowed by default.
    public const string EntraClientAppId = "00000000-0000-4000-8000-0000000000bb";

    // Each factory gets its own database, named after a new GUID. In-memory by default;
    // UseFileDatabase switches to a temporary file (see DatabaseConnectionString).
    private readonly string _databaseName = $"quotes-{Guid.NewGuid():N}";
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"Quotes.Tests.Integration-{Guid.NewGuid():N}.db");
    private readonly Lock _keepAliveLock = new();
    private SqliteConnection? _keepAlive;
    private readonly ConcurrentSaveGate _saveGate = new();
    private readonly CommandCancellationInterceptor _commandCancellation = new();
    private readonly DatabaseCommandCounter _commandCounter = new();
    private readonly DatabaseFailureInjector _databaseFailure = new();
    private readonly ConcurrencyConflictSimulator _concurrencyConflict = new();
    private readonly SemaphoreSlim _testUserLock = new(1, 1);
    private string? _signingKeySetting;
    private bool _testUserCreated;

    // Every factory gets its own random signing key and test password, created at
    // runtime. Nothing secret is stored in the repository.
    public QuotesApiFactory(int signingKeyBytes = 32)
    {
        SigningKey = RandomNumberGenerator.GetBytes(signingKeyBytes);
        _signingKeySetting = Convert.ToBase64String(SigningKey);
    }

    // For classes that create their factory per test: file-backed only when the running
    // test method has [FileDatabase]; every other test gets the in-memory default.
    public static QuotesApiFactory ForCurrentTest()
    {
        var method = (TestContext.Current.TestMethod as IXunitTestMethod)?.Method
            ?? throw new InvalidOperationException("ForCurrentTest must be called while an xUnit test is running.");
        return new QuotesApiFactory { UseFileDatabase = method.IsDefined(typeof(FileDatabaseAttribute), inherit: false) };
    }

    // For startup-validation tests: the exact Jwt:SigningKey value, or null for a missing key.
    public static QuotesApiFactory WithSigningKeySetting(string? value) => new() { _signingKeySetting = value };

    public FakeClock Clock { get; } = new(new DateTimeOffset(2026, 4, 5, 6, 7, 8, TimeSpan.Zero));
    public CommandCancellationInterceptor CommandCancellation => _commandCancellation;
    public DatabaseCommandCounter DatabaseCommands => _commandCounter;
    public DatabaseFailureInjector DatabaseFailure => _databaseFailure;

    // Which commands the provider accepted and which failed outright, on this host.
    public CommandOutcomeRecorder CommandOutcomes { get; } = new();
    public byte[] SigningKey { get; }
    public string TestUserPassword { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
    public CapturingLogSink Logs { get; } = new();

    // Stands in for Entra's signing key. Created per factory; the private key
    // never leaves memory.
    public RsaSecurityKey EntraSigningKey { get; } = new(RSA.Create(2048)) { KeyId = EntraKeyId };

    // Entra ID is on by default, so every test (including the Day 2 ones) runs with
    // both schemes active. Set false to test the internal-only configuration.
    public bool EntraEnabled { get; init; } = true;

    // EntraId:AllowedClientIds. Empty means the setting is absent.
    public IReadOnlyList<string> EntraAllowedClientIds { get; init; } = [EntraClientAppId];

    // Replaces individual settings (for example EntraId:* or AuthenticationErrors:*).
    public IReadOnlyDictionary<string, string?> SettingOverrides { get; init; } =
        new Dictionary<string, string?>();

    // Logs always receives the events the configured Serilog levels allow. True lowers
    // every level to Verbose, so framework and SQL logs are captured too.
    public bool CaptureAllLogs { get; init; }

    // False (default): a named, shared-cache in-memory SQLite database that lives as long
    // as this factory. True: a temporary SQLite file, for tests that need file-level
    // behaviour: SQLite's database write lock (SQLITE_BUSY between connections),
    // concurrent writers on separate connections, or deleting the file on dispose.
    public bool UseFileDatabase { get; init; }

    // File database only: SQLite's "Default Timeout" in seconds, i.e. how long a command waits
    // for another connection's write lock. null keeps the provider default (30 s). A test that
    // really holds the lock sets a short value so the wait is bounded by design.
    public int? FileDatabaseTimeoutSeconds { get; init; }

    // OpenTelemetry:Otlp:Endpoint. Empty (default) means no exporter, so tests never send
    // spans anywhere, even in the Development environment, whose appsettings sets one.
    public string OtlpEndpoint { get; init; } = string.Empty;

    // False: the Entra handler downloads metadata and keys over the network, through the
    // API's real "entra-metadata" resilience pipeline (a test points EntraId:Instance at a
    // loopback server and supplies ConfigureServices). True (default): in-memory metadata.
    public bool InMemoryEntraMetadata { get; init; } = true;

    // Extra service registrations applied last, for a test that must replace a dependency.
    public Action<IServiceCollection>? ConfigureServices { get; init; }

    // True adds Spans to this host's TracerProvider (the real registration, not a separate
    // listener), so a test can check the spans the app produced.
    public bool CollectSpans { get; init; }
    public SpanCollector Spans { get; } = new();

    // ApplicationInsights:* host settings. Azure Monitor is forced off unless a test sets
    // ApplicationInsights:Enabled here, so a developer's environment variables can never
    // make the tests export to Azure.
    public IReadOnlyDictionary<string, string?> ApplicationInsightsSettings { get; init; } =
        new Dictionary<string, string?>();

    // Replaces the API's Key Vault client. Required when a test enables Azure Monitor, so
    // no test reads a real vault.
    public SecretClient? SecretClient { get; init; }

    // With Azure Monitor enabled: every log record that reaches the OpenTelemetry pipeline.
    public LogRecordCollector LogRecords { get; } = new();

    private bool AzureMonitorEnabled =>
        ApplicationInsightsSettings.TryGetValue(AzureMonitorExtensions.EnabledSetting, out var enabled)
        && bool.TryParse(enabled, out var value) && value;

    // Every DbContext opens its own connection with this string; none is shared.
    // Pooling=False: a pooled connection would keep an in-memory database alive (and a
    // file open) after the host is disposed.
    public string DatabaseConnectionString => UseFileDatabase
        ? new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false, DefaultTimeout = FileDatabaseTimeoutSeconds ?? new SqliteConnectionStringBuilder().DefaultTimeout }.ToString()
        : new SqliteConnectionStringBuilder
        {
            DataSource = _databaseName,
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        }.ToString();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // A named in-memory database exists only while at least one connection to it is
        // open. Open the keep-alive connection before the host starts, so the database
        // survives between the startup migration and every later request.
        EnsureKeepAliveConnectionOpen();

        // Not Development: the development user seed must never run in tests. User
        // Secrets and environment variables are removed below in every environment.
        builder.UseEnvironment("Testing");

        // Program reads Database:Provider and the connection string while it registers
        // services, before ConfigureAppConfiguration below removes environment variables and
        // User Secrets. UseSetting values are visible at that point and win over both, so a
        // developer's Database__Provider=SqlServer can never redirect these tests.
        // SqliteProviderIsolationTests checks this.
        builder.UseSetting(InfrastructureExtensions.ProviderSetting, InfrastructureExtensions.SqliteProvider);
        builder.UseSetting("ConnectionStrings:DefaultConnection", DatabaseConnectionString);
        builder.UseSetting(TelemetryExtensions.OtlpEndpointSetting, OtlpEndpoint);
        builder.UseSetting(AzureMonitorExtensions.EnabledSetting, "false");
        foreach (var (key, value) in ApplicationInsightsSettings)
            builder.UseSetting(key, value);
        if (AzureMonitorEnabled && SecretClient is null)
            throw new InvalidOperationException("A test that enables Azure Monitor must set SecretClient.");

        builder.ConfigureAppConfiguration((_, config) =>
        {
            RemoveMachineSpecificSources(config);

            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = Issuer,
                ["Jwt:Audience"] = Audience,
                ["Jwt:AccessTokenMinutes"] = "15",
                ["Jwt:SigningKey"] = _signingKeySetting,
                ["EntraId:Enabled"] = EntraEnabled ? "true" : "false",
                ["EntraId:TenantId"] = EntraTenantId,
                ["EntraId:ClientId"] = EntraClientId,
                // Most tests assert the error_description text, so details are on.
                // Tests of the default behaviour override this with "".
                ["AuthenticationErrors:IncludeDetails"] = "true"
            });
            config.AddInMemoryCollection(EntraAllowedClientIds.Select((id, index) =>
                KeyValuePair.Create<string, string?>($"EntraId:AllowedClientIds:{index}", id)));
            if (CaptureAllLogs)
                config.AddInMemoryCollection(AllSerilogLevelsVerbose(config));
            config.AddInMemoryCollection(SettingOverrides);
        });

        builder.ConfigureTestServices(services =>
        {
            // AddSerilogLogging's ReadFrom.Services adds this sink to the host's logger.
            services.AddSingleton<ILogEventSink>(Logs);

            if (CollectSpans)
                services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddProcessor(Spans));

            if (SecretClient is not null)
            {
                services.RemoveAll<SecretClient>();
                services.AddSingleton(SecretClient);
            }

            if (AzureMonitorEnabled)
                services.ConfigureOpenTelemetryLoggerProvider(logging => logging.AddProcessor(LogRecords));

            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(Clock);

            // Instead of downloading Entra's metadata and keys over the network, the
            // Entra handler gets them from memory. Runs after JwtBearer's own
            // post-configuration, so it replaces the network-backed manager.
            if (InMemoryEntraMetadata)
            {
                services.PostConfigure<JwtBearerOptions>(AuthenticationExtensions.EntraIdScheme, options =>
                {
                    var metadata = new OpenIdConnectConfiguration { Issuer = EntraIssuer };
                    metadata.SigningKeys.Add(EntraSigningKey);
                    options.Configuration = metadata;
                    options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
                });
            }

            ConfigureServices?.Invoke(services);

            services.RemoveAll<IDbContextOptionsConfiguration<QuoteDbContext>>();
            var connectionString = DatabaseConnectionString;

            services.AddDbContext<QuoteDbContext>(options =>
                options.UseSqlite(connectionString)
                    .AddInterceptors(_saveGate, _commandCancellation, _commandCounter, _concurrencyConflict, _databaseFailure, CommandOutcomes));
        });
    }

    // Tests must not depend on the developer's machine. User Secrets (loaded in the
    // Development environment) and unprefixed environment variables would otherwise
    // add or override settings, such as real EntraId values, that the test values
    // above do not cover. ASPNETCORE_/DOTNET_ host settings are kept.
    public static void RemoveMachineSpecificSources(IConfigurationBuilder config)
    {
        var machineSpecific = config.Sources
            .Where(source => source is JsonConfigurationSource { Path: "secrets.json" }
                || source is EnvironmentVariablesConfigurationSource { Prefix: null or "" })
            .ToList();

        foreach (var source in machineSpecific)
            config.Sources.Remove(source);
    }

    // The default level and every override that the configuration sources so far
    // define (appsettings.json and appsettings.{Environment}.json), set to Verbose.
    private static Dictionary<string, string?> AllSerilogLevelsVerbose(IConfigurationBuilder config)
    {
        // Read from a copy: under minimal hosting, config is the app's ConfigurationManager,
        // whose Build() returns itself. Disposing the copy releases its file watchers.
        var copy = new ConfigurationBuilder();
        foreach (var source in config.Sources)
            copy.Add(source);
        using var current = (ConfigurationRoot)copy.Build();
        var levels = current.GetSection("Serilog:MinimumLevel:Override").GetChildren()
            .ToDictionary(child => child.Path, string? (_) => "Verbose");
        levels["Serilog:MinimumLevel:Default"] = "Verbose";
        return levels;
    }

    public void CoordinateNextTwoSaves() => _saveGate.Arm();

    // The next SaveChanges fails with DbUpdateConcurrencyException. After the
    // failed transaction rolls back (releasing the write lock), competingWrite runs,
    // standing in for another request that changed the data in between.
    public void SimulateConcurrencyConflictOnNextSave(Func<Task>? competingWrite = null) =>
        _concurrencyConflict.Arm(competingWrite);

    // Starts the server, creates the test user, logs in through the real
    // POST /api/auth/login, and sends the access token on every request. Each
    // request is still checked by the real JwtBearer handler and RequireAuthorization().
    public Task<HttpClient> CreateAuthenticatedClientAsync(CancellationToken ct) =>
        AuthenticateAsync(CreateClient(), ct);

    // For a client whose settings (such as Timeout) must be set before its first request.
    public async Task<HttpClient> AuthenticateAsync(HttpClient client, CancellationToken ct)
    {
        var login = await LoginAsync(client, ct);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        return client;
    }

    public async Task<LoginResponse> LoginAsync(HttpClient client, CancellationToken ct)
    {
        await EnsureTestUserAsync(ct);

        using var response = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(TestUserEmail, TestUserPassword), ct);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Test login failed with {(int)response.StatusCode}.");

        return await response.Content.ReadFromJsonAsync<LoginResponse>(ct)
            ?? throw new InvalidOperationException("Test login returned no body.");
    }

    // The owner key that OwnerResolver derives for the test user's internal token.
    public async Task<string> TestUserOwnerIdAsync(CancellationToken ct)
    {
        await EnsureTestUserAsync(ct);
        await using var scope = Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var user = await users.GetByEmailAsync(User.NormalizeEmail(TestUserEmail), ct)
            ?? throw new InvalidOperationException("The test user does not exist.");
        return $"internal:{user.Id}";
    }

    public async Task EnsureTestUserAsync(CancellationToken ct)
    {
        await _testUserLock.WaitAsync(ct);
        try
        {
            if (_testUserCreated)
                return;

            await using var scope = Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();

            // Work factor 4 keeps the tests fast. BCrypt stores the work factor in
            // the hash, so the production login code is the same.
            await users.AddAsync(new User(TestUserEmail, BCrypt.Net.BCrypt.HashPassword(TestUserPassword, 4)), ct);
            _testUserCreated = true;
        }
        finally
        {
            _testUserLock.Release();
        }
    }

    // Called for this factory and again for every host derived with WithWebHostBuilder;
    // they share this factory's database, so the connection is opened only once.
    private void EnsureKeepAliveConnectionOpen()
    {
        if (UseFileDatabase)
            return;

        lock (_keepAliveLock)
        {
            if (_keepAlive is not null)
                return;

            var connection = new SqliteConnection(DatabaseConnectionString);
            connection.Open();
            _keepAlive = connection;
        }
    }

    public override async ValueTask DisposeAsync()
    {
        try
        {
            // Disposes this host and every host derived with WithWebHostBuilder. Also
            // reached when startup failed, because the tests always dispose the factory.
            await base.DisposeAsync();
        }
        finally
        {
            _testUserLock.Dispose();
            EntraSigningKey.Rsa.Dispose();

            // Closing the last connection ends the in-memory database.
            SqliteConnection? keepAlive;
            lock (_keepAliveLock)
            {
                keepAlive = _keepAlive;
                _keepAlive = null;
            }

            if (keepAlive is not null)
                await keepAlive.DisposeAsync();

            if (UseFileDatabase)
                File.Delete(_databasePath);
        }
    }

}

internal sealed class ConcurrencyConflictSimulator : ISaveChangesInterceptor, IDbTransactionInterceptor
{
    private int _armed;
    private Func<Task>? _competingWrite;
    private Func<Task>? _pendingWrite;

    public void Arm(Func<Task>? competingWrite)
    {
        _competingWrite = competingWrite;
        Volatile.Write(ref _armed, 1);
    }

    public ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _armed, 0) == 1)
        {
            _pendingWrite = _competingWrite ?? (() => Task.CompletedTask);
            throw new DbUpdateConcurrencyException("Simulated concurrency conflict.");
        }

        return ValueTask.FromResult(result);
    }

    public async Task TransactionRolledBackAsync(
        DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _pendingWrite, null) is { } write)
            await write();
    }
}

internal sealed class CommandCancellationInterceptor : DbCommandInterceptor
{
    private TaskCompletionSource _started = NewSignal();
    private TaskCompletionSource _cancellationObserved = NewSignal();
    private TaskCompletionSource _completed = NewSignal();
    private TaskCompletionSource _continue = NewSignal();
    private int _armed;
    private bool _writesOnly;

    private static readonly TimeSpan ContinueTimeout = TimeSpan.FromSeconds(30);
    private CancellationToken _observedToken;
    private string _observedCommandText = string.Empty;

    public Task Started => _started.Task;
    public Task CancellationObserved => _cancellationObserved.Task;
    public Task Completed => _completed.Task;
    public CancellationToken ObservedToken => _observedToken;

    // The SQL of the command the interceptor held. Lets a test prove it stopped at the
    // boundary it meant to (a read, or an INSERT/UPDATE/DELETE inside SaveChanges).
    public string ObservedCommandText => _observedCommandText;

    public void Continue() => _continue.TrySetResult();

    // writesOnly: hold the first INSERT, UPDATE or DELETE instead of the first command. EF Core
    // runs those inside the SaveChanges transaction, so cancelling there is the pre-commit boundary.
    public void Arm(bool writesOnly = false)
    {
        _started = NewSignal();
        _cancellationObserved = NewSignal();
        _completed = NewSignal();
        _continue = NewSignal();
        _observedToken = default;
        _observedCommandText = string.Empty;
        _writesOnly = writesOnly;
        Volatile.Write(ref _armed, 1);
    }

    public void Disarm() => Volatile.Write(ref _armed, 0);

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        await HoldIfArmedAsync(command, cancellationToken);
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        await HoldIfArmedAsync(command, cancellationToken);
        return result;
    }

    private async ValueTask HoldIfArmedAsync(DbCommand command, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _armed) == 0 || (_writesOnly && !IsWrite(command.CommandText)))
            return;
        if (Interlocked.Exchange(ref _armed, 0) == 0)
            return;

        _observedToken = cancellationToken;
        _observedCommandText = command.CommandText;
        _started.TrySetResult();

        try
        {
            // Bounded, so a test that never calls Continue() fails with a clear
            // message instead of waiting forever.
            await _continue.Task.WaitAsync(ContinueTimeout, cancellationToken);
            _completed.TrySetResult();
        }
        catch (OperationCanceledException)
        {
            _cancellationObserved.TrySetResult();
            throw;
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException(
                $"The armed database command waited {ContinueTimeout.TotalSeconds:0} s for the test to call " +
                $"{nameof(CommandCancellationInterceptor)}.{nameof(Continue)}() or cancel the request.", ex);
        }
    }

    private static bool IsWrite(string sql)
    {
        var text = sql.AsSpan().TrimStart();
        return text.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase);
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
