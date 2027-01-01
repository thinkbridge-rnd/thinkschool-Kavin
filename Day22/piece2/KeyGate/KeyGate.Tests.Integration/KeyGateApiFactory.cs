using KeyGate.Access.Infrastructure.Persistence;
using KeyGate.SharedKernel;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KeyGate.Tests.Integration;

// One isolated host and database per test. The default database is a named in-memory SQLite
// database kept alive by one open connection. Concurrency tests ask for a temporary file
// database instead: in-memory shared-cache SQLite answers concurrent writers with table
// locks, which is a different behaviour from the file database the service really uses.
internal sealed class KeyGateApiFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly string? _databaseFile;
    private readonly SqliteConnection? _keepAlive;

    private readonly bool _useTestAuthentication;

    // useTestAuthentication: false keeps the host's own authentication, to show that the
    // production default authenticates nobody.
    private readonly string _environment;

    // environment defaults to Production, so ordinary tests also prove that they do not
    // depend on the Development-only header scheme.
    public KeyGateApiFactory(
        bool useFileDatabase = false, bool useTestAuthentication = true, string environment = "Production")
    {
        _useTestAuthentication = useTestAuthentication;
        _environment = environment;

        if (useFileDatabase)
        {
            _databaseFile = Path.Combine(Path.GetTempPath(), $"keygate-test-{Guid.NewGuid():N}.db");
            _connectionString = $"Data Source={_databaseFile};Pooling=False";
        }
        else
        {
            _connectionString = $"Data Source=keygate-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
            _keepAlive = new SqliteConnection(_connectionString);
            _keepAlive.Open();
        }
    }

    public FakeClock Clock { get; } = new(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));

    public DatabaseFailureSwitch DatabaseFailure { get; } = new();

    // A client that the API sees as this authenticated developer.
    public HttpClient CreateClientFor(Guid developerId) => CreateClientWithHeader(developerId.ToString());

    public HttpClient CreateClientWithHeader(string developerHeaderValue)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.DeveloperHeader, developerHeaderValue);
        return client;
    }

    // Reads the database directly, outside the API, to check what was really stored.
    public async Task<T> WithDatabaseAsync<T>(Func<AccessDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AccessDbContext>());
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);
        builder.UseSetting("ConnectionStrings:KeyGateAccess", _connectionString);

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IClock>(Clock);
            services.ConfigureDbContext<AccessDbContext>(
                options => options.AddInterceptors(new FailingConnectionInterceptor(DatabaseFailure)));
            if (_useTestAuthentication)
            {
                services
                    .AddAuthentication(TestAuthHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
            }
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();

        _keepAlive?.Dispose();
        if (_databaseFile is not null)
        {
            SqliteConnection.ClearAllPools();
            File.Delete(_databaseFile);
        }

        GC.SuppressFinalize(this);
    }
}
