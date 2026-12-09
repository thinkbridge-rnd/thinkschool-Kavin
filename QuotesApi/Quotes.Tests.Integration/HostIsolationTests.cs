using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.Integration;

// Proves the isolation every other integration test relies on: each QuotesApiFactory
// is its own in-memory host with its own SQLite database (a named shared-cache
// in-memory database by default, a temporary file when UseFileDatabase is set),
// FakeClock, signing key and test user, and nothing leaks between hosts. Each test
// creates its hosts itself; there is no shared fixture.
public sealed class HostIsolationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreatedQuote_InOneHost_IsNotVisibleInAnotherHost()
    {
        // Arrange
        await using var first = new QuotesApiFactory();
        await using var second = new QuotesApiFactory();
        using var firstClient = await first.CreateAuthenticatedClientAsync(Ct);
        using var secondClient = second.CreateClient();

        // Act
        using var created = await firstClient.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Only in the first host."), Ct);
        var quote = await created.Content.ReadFromJsonAsync<QuoteResponse>(Ct);
        using var listInSecond = await secondClient.GetAsync("/api/quotes", Ct);
        using var byIdInSecond = await secondClient.GetAsync($"/api/quotes/{quote!.Id}", Ct);

        // Assert
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        (await listInSecond.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct)).Should().BeEmpty();
        byIdInSecond.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task FakeClock_AdvancedInOneHost_DoesNotMoveAnotherHostsClock()
    {
        // Arrange: both hosts issue a 15-minute access token at the same fake instant
        await using var advanced = new QuotesApiFactory();
        await using var untouched = new QuotesApiFactory();
        using var advancedClient = await advanced.CreateAuthenticatedClientAsync(Ct);
        using var untouchedClient = await untouched.CreateAuthenticatedClientAsync(Ct);
        var untouchedStart = untouched.Clock.UtcNow;

        // Act
        advanced.Clock.Advance(TimeSpan.FromMinutes(15));
        using var expired = await advancedClient.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "After expiry."), Ct);
        using var stillValid = await untouchedClient.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Same instant as before."), Ct);

        // Assert
        expired.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        stillValid.StatusCode.Should().Be(HttpStatusCode.Created);
        untouched.Clock.UtcNow.Should().Be(untouchedStart);
        advanced.Clock.UtcNow.Should().Be(untouchedStart.AddMinutes(15));
    }

    [Fact]
    public async Task Tokens_IssuedByOneHost_AreRejectedByAnotherHost()
    {
        // Arrange: each host has its own random signing key and its own users table
        await using var issuer = new QuotesApiFactory();
        await using var other = new QuotesApiFactory();
        using var issuerClient = issuer.CreateClient();
        var login = await issuer.LoginAsync(issuerClient, Ct);
        using var otherClient = other.CreateClient();
        otherClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);

        // Act
        using var create = await otherClient.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Foreign token."), Ct);
        using var refresh = await otherClient.PostAsJsonAsync(
            "/api/auth/refresh", new RefreshTokenRequest(login.RefreshToken), Ct);

        // Assert
        create.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        refresh.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await using var scope = other.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        (await db.Quotes.IgnoreQueryFilters().CountAsync(Ct)).Should().Be(0);
        (await db.RefreshTokens.CountAsync(Ct)).Should().Be(0);
    }

    [Fact]
    public async Task FreshClient_FromTheSameHost_HasNoAuthenticationButSeesTheHostsData()
    {
        // Arrange
        await using var factory = new QuotesApiFactory();
        using var authenticated = await factory.CreateAuthenticatedClientAsync(Ct);
        using var created = await authenticated.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Shared within one host."), Ct);
        using var fresh = factory.CreateClient();

        // Act
        using var list = await fresh.GetAsync("/api/quotes", Ct);
        using var create = await fresh.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "No token."), Ct);

        // Assert
        fresh.DefaultRequestHeaders.Authorization.Should().BeNull();
        (await list.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct))
            .Should().ContainSingle().Which.Text.Should().Be("Shared within one host.");
        create.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task InMemoryDatabase_DefaultFactory_UsesANamedSharedCacheMemoryDatabase()
    {
        // Arrange
        await using var factory = new QuotesApiFactory();
        using var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();

        // Act
        var settings = new SqliteConnectionStringBuilder(db.Database.GetConnectionString());
        await db.Database.OpenConnectionAsync(Ct);
        var file = await db.Database
            .SqlQueryRaw<string>("SELECT file AS Value FROM pragma_database_list WHERE name = 'main'")
            .SingleAsync(Ct);

        // Assert
        factory.UseFileDatabase.Should().BeFalse();
        settings.Mode.Should().Be(SqliteOpenMode.Memory);
        settings.Cache.Should().Be(SqliteCacheMode.Shared);
        settings.Pooling.Should().BeFalse();
        settings.DataSource.Should().MatchRegex("^quotes-[0-9a-f]{32}$");
        file.Should().BeEmpty("SQLite reports no file for an in-memory database");
        File.Exists(settings.DataSource).Should().BeFalse();
        File.Exists(Path.Combine(Path.GetTempPath(), settings.DataSource)).Should().BeFalse();
    }

    [Fact]
    public async Task InMemoryDatabase_TwoFactories_HaveDifferentDatabaseNames()
    {
        // Arrange
        await using var first = new QuotesApiFactory();
        await using var second = new QuotesApiFactory();
        using var firstClient = first.CreateClient();
        using var secondClient = second.CreateClient();

        // Act
        var firstName = DatabasePath(first);
        var secondName = DatabasePath(second);

        // Assert
        firstName.Should().StartWith("quotes-");
        secondName.Should().StartWith("quotes-");
        firstName.Should().NotBe(secondName);
    }

    [Fact]
    public async Task InMemoryDatabase_DataWrittenByOneRequest_IsReadByLaterRequests()
    {
        // Arrange
        await using var factory = new QuotesApiFactory();
        using var client = await factory.CreateAuthenticatedClientAsync(Ct);
        using var created = await client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Kept between requests."), Ct);
        var quote = await created.Content.ReadFromJsonAsync<QuoteResponse>(Ct);

        // Act
        using var byId = await client.GetAsync($"/api/quotes/{quote!.Id}", Ct);
        using var list = await client.GetAsync("/api/quotes", Ct);

        // Assert
        byId.StatusCode.Should().Be(HttpStatusCode.OK);
        (await byId.Content.ReadFromJsonAsync<QuoteResponse>(Ct))!.Text.Should().Be("Kept between requests.");
        (await list.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct)).Should().ContainSingle();
    }

    [Fact]
    public async Task InMemoryDatabase_SeparateDbContextsInOneHost_UseOwnConnectionsToTheSameDatabase()
    {
        // Arrange
        await using var factory = new QuotesApiFactory();
        using var client = factory.CreateClient();
        await using var writerScope = factory.Services.CreateAsyncScope();
        await using var readerScope = factory.Services.CreateAsyncScope();
        var writer = writerScope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var reader = readerScope.ServiceProvider.GetRequiredService<QuoteDbContext>();

        // Act
        writer.Quotes.Add(Quote.Create("Ada", "Written by one context.", "internal:1").Value);
        await writer.SaveChangesAsync(Ct);
        var seenByReader = await reader.Quotes.Select(quote => quote.Text).ToListAsync(Ct);

        // Assert
        writer.Database.GetDbConnection().Should().NotBeSameAs(reader.Database.GetDbConnection());
        seenByReader.Should().Equal("Written by one context.");
    }

    [Fact]
    public async Task InMemoryDatabase_AfterTheHostAndAllConnectionsAreDisposed_NoLongerExists()
    {
        // Arrange
        var factory = new QuotesApiFactory();
        using (var client = await factory.CreateAuthenticatedClientAsync(Ct))
        {
            using var created = await client.PostAsJsonAsync(
                "/api/quotes", new CreateQuoteRequest("Ada", "Gone after dispose."), Ct);
            created.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var connectionString = factory.DatabaseConnectionString;

        // Act
        await factory.DisposeAsync();
        await using var probe = new SqliteConnection(connectionString);
        await probe.OpenAsync(Ct);
        await using var command = probe.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master";
        var objects = (long)(await command.ExecuteScalarAsync(Ct))!;

        // Assert: opening the same name again creates a new, empty database
        objects.Should().Be(0);
    }

    [Fact]
    public async Task InMemoryDatabase_HostDerivedWithWebHostBuilder_SharesTheFactorysDatabase()
    {
        // Arrange
        await using var factory = new QuotesApiFactory();
        using var client = await factory.CreateAuthenticatedClientAsync(Ct);
        using var created = await client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Seen by the derived host."), Ct);
        using var derived = factory.WithWebHostBuilder(_ => { });
        using var derivedClient = derived.CreateClient();

        // Act
        using var list = await derivedClient.GetAsync("/api/quotes", Ct);

        // Assert
        (await list.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct))
            .Should().ContainSingle().Which.Text.Should().Be("Seen by the derived host.");
    }

    [Fact]
    public async Task InMemoryDatabase_StartupFails_KeepAliveConnectionIsClosedOnDispose()
    {
        // Arrange: a missing signing key makes startup throw (after the startup migration)
        var factory = QuotesApiFactory.WithSigningKeySetting(null);
        var startup = () => factory.CreateClient();
        startup.Should().Throw<Exception>();
        var connectionString = factory.DatabaseConnectionString;
        await CreateMarkerTableAsync(connectionString);
        var markerKeptAlive = await CountTablesAsync(connectionString, "Marker");

        // Act
        await factory.DisposeAsync();
        var tablesAfterDispose = await CountTablesAsync(connectionString);

        // Assert
        markerKeptAlive.Should().Be(1, "the keep-alive connection held the database open");
        tablesAfterDispose.Should().Be(0, "disposing the factory closed the last connection");
    }

    [Fact]
    [FileDatabase("Verifies that ForCurrentTest honours this attribute.")]
    public async Task ForCurrentTest_TestWithFileDatabaseAttribute_CreatesAFileBackedFactory()
    {
        // Arrange
        await using var factory = QuotesApiFactory.ForCurrentTest();

        // Act
        using var client = factory.CreateClient();
        var path = DatabasePath(factory);

        // Assert
        factory.UseFileDatabase.Should().BeTrue();
        File.Exists(path).Should().BeTrue();
    }

    [Fact]
    public async Task ForCurrentTest_TestWithoutFileDatabaseAttribute_CreatesAnInMemoryFactory()
    {
        // Arrange
        await using var factory = QuotesApiFactory.ForCurrentTest();

        // Act
        using var client = factory.CreateClient();
        var settings = new SqliteConnectionStringBuilder(factory.DatabaseConnectionString);

        // Assert
        factory.UseFileDatabase.Should().BeFalse();
        settings.Mode.Should().Be(SqliteOpenMode.Memory);
    }

    [Fact]
    public async Task FileDatabase_EachHost_UsesItsOwnFileAndDeletesItOnDispose()
    {
        // Arrange
        var first = new QuotesApiFactory { UseFileDatabase = true };
        var second = new QuotesApiFactory { UseFileDatabase = true };
        using var firstClient = first.CreateClient();
        using var secondClient = second.CreateClient();

        // Act
        var firstPath = DatabasePath(first);
        var secondPath = DatabasePath(second);
        var bothExistedWhileRunning = File.Exists(firstPath) && File.Exists(secondPath);
        await first.DisposeAsync();
        await second.DisposeAsync();

        // Assert
        firstPath.Should().NotBe(secondPath);
        Path.GetFileName(firstPath).Should().StartWith("Quotes.Tests.Integration-").And.EndWith(".db");
        bothExistedWhileRunning.Should().BeTrue();
        File.Exists(firstPath).Should().BeFalse();
        File.Exists(secondPath).Should().BeFalse();
    }

    [Fact]
    public async Task ParallelHosts_CreatingQuotesConcurrently_EachSeeOnlyTheirOwnData()
    {
        // Arrange: host i creates i + 1 quotes, all hosts at the same time
        const int hostCount = 6;
        var factories = Enumerable.Range(0, hostCount).Select(_ => new QuotesApiFactory()).ToArray();

        try
        {
            // Act
            var results = await Task.WhenAll(factories.Select(async (factory, index) =>
            {
                using var client = await factory.CreateAuthenticatedClientAsync(Ct);
                for (var n = 0; n <= index; n++)
                {
                    using var created = await client.PostAsJsonAsync(
                        "/api/quotes", new CreateQuoteRequest($"Host {index}", $"Quote {n}"), Ct);
                    created.EnsureSuccessStatusCode();
                }

                using var list = await client.GetAsync("/api/quotes?size=100", Ct);
                return (Index: index, Quotes: await list.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct));
            }));

            // Assert
            foreach (var (index, quotes) in results)
            {
                quotes.Should().HaveCount(index + 1);
                quotes!.Should().OnlyContain(quote => quote.Author == $"Host {index}");
            }
        }
        finally
        {
            foreach (var factory in factories)
                await factory.DisposeAsync();
        }
    }

    private static async Task CreateMarkerTableAsync(string connectionString)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE Marker (Id INTEGER)";
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> CountTablesAsync(string connectionString, string? name = null)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND ($name IS NULL OR name = $name)";
        command.Parameters.AddWithValue("$name", (object?)name ?? DBNull.Value);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static string DatabasePath(QuotesApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<QuoteDbContext>().Database.GetDbConnection().DataSource;
    }
}
