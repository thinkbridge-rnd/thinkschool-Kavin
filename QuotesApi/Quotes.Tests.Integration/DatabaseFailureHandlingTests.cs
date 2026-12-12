using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Authorization;
using QuotesApi.Data;
using QuotesApi.Middleware;
using QuotesApi.Models;
using Serilog.Events;
using Xunit;

namespace Quotes.Tests.Integration;

// Confirmed transient database failures (SQLite SQLITE_BUSY) on the real endpoints.
// The failure is injected before the command reaches the database, so it is deterministic
// and nothing can have been written. The real-lock variant is in RealDatabaseLockTests.
public sealed class DatabaseFailureHandlingTests : IAsyncLifetime
{
    private const int SqliteBusy = 5;
    private const int SqliteConstraint = 19;
    private readonly QuotesApiFactory _factory = new();
    private HttpClient? _client;

    private HttpClient Client => _client ?? throw new InvalidOperationException("InitializeAsync has not run.");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _client = await _factory.CreateAuthenticatedClientAsync(Ct);

    private static SqliteException Busy() =>
        new("SQLite Error 5: database is locked.", SqliteBusy);

    // Every endpoint that carries DatabaseRetrySafeMetadata, and only those.
    private static readonly string[] Verified =
    [
        "GET /api/quotes",
        "GET /api/quotes/{id}",
        "POST /api/quotes",
        "DELETE /api/quotes/{id}",
        "GET /api/collections/{id}",
        "POST /api/collections",
        "POST /api/collections/{id}/items",
        "DELETE /api/collections/{id}/items/{quoteId}"
    ];

    public static TheoryData<string> VerifiedEndpoints()
    {
        var data = new TheoryData<string>();
        foreach (var endpoint in Verified)
            data.Add(endpoint);
        return data;
    }

    [Theory]
    [MemberData(nameof(VerifiedEndpoints))]
    public async Task InjectedBusy_OnVerifiedEndpoint_Returns503WithRetryAfterAndGenericBody(string endpoint)
    {
        // Arrange: fixtures exist before the failure is armed.
        var quote = await CreateQuoteAsync("Existing quote.");
        var collection = await CreateCollectionAsync("Existing collection");
        if (endpoint.StartsWith("DELETE /api/collections", StringComparison.Ordinal))
            await AddItemAsync(collection.Id, quote.Id);
        var before = await CountsAsync();
        using var request = BuildRequest(endpoint, quote.Id, collection.Id);
        using var failure = _factory.DatabaseFailure.Arm(Busy);

        // Act
        using var response = await Client.SendAsync(request, Ct);
        _factory.DatabaseFailure.Disarm();

        // Assert: 503 with a Retry-After and a generic body. The failure is injected before
        // the command runs, so the unchanged counts only guard against a side effect that
        // happens before the failing command; they do not prove a rollback.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(ExceptionMiddleware.RetryAfterSeconds.ToString(), Assert.Single(response.Headers.GetValues("Retry-After")));
        await AssertGenericProblemAsync(response, 503);
        Assert.Equal(before, await CountsAsync());
    }

    [Theory]
    [InlineData("login")]
    [InlineData("refresh")]
    public async Task InjectedBusy_OnAuthenticationEndpoint_Returns503WithoutRetryAfter(string endpoint)
    {
        // Arrange: a refresh token must exist before the failure is armed.
        using var loginClient = _factory.CreateClient();
        var login = await _factory.LoginAsync(loginClient, Ct);
        using var request = endpoint == "login"
            ? new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
            {
                Content = JsonContent.Create(new LoginRequest(QuotesApiFactory.TestUserEmail, _factory.TestUserPassword))
            }
            : new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh")
            {
                Content = JsonContent.Create(new RefreshTokenRequest(login.RefreshToken))
            };
        using var failure = _factory.DatabaseFailure.Arm(Busy);

        // Act
        using var anonymousClient = _factory.CreateClient();
        using var response = await anonymousClient.SendAsync(request, Ct);

        // Assert: a refresh-token flow commits in several steps, so no retry promise is made.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.False(response.Headers.Contains("Retry-After"));
        await AssertGenericProblemAsync(response, 503);
    }

    [Fact]
    public async Task InjectedBusy_ThenRecovery_SavesTheNextRequest()
    {
        // Arrange
        using var failure = _factory.DatabaseFailure.Arm(Busy);
        using var failed = await Client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Fails while busy."), Ct);
        _factory.DatabaseFailure.Disarm();

        // Act: the database is available again.
        using var succeeded = await Client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Saved after recovery."), Ct);

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal(HttpStatusCode.Created, succeeded.StatusCode);
        var all = await GetAllQuotesAsync();
        Assert.Equal("Saved after recovery.", Assert.Single(all).Text);
    }

    [Fact]
    public async Task InjectedBusy_LogsWarningWithExactCode_TagsTheTrace_AndRequestCompletionStaysError()
    {
        // Arrange: the request joins a known trace so its activity can be found.
        using var capture = new FailureActivityCapture();
        Client.DefaultRequestHeaders.Add("traceparent", capture.Traceparent);
        using var failure = _factory.DatabaseFailure.Arm(Busy);

        // Act
        using var response = await Client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Text."), Ct);
        var activity = await capture.NextAsync(); // the activity stops after every log event of the request

        // Assert: the middleware's own event is a Warning without an exception object, with
        // the structured provider, code and Retry-After flag.
        var warning = Assert.Single(_factory.Logs.Events, e => CapturingLogSink.CategoryOf(e) == typeof(ExceptionMiddleware).FullName);
        Assert.Equal(LogEventLevel.Warning, warning.Level);
        Assert.Null(warning.Exception);
        Assert.Equal(SqliteBusy, Assert.IsType<int>(Scalar(warning, "DatabaseErrorCode")));
        Assert.Equal("sqlite", Scalar(warning, "DatabaseProvider"));
        Assert.Equal(true, Scalar(warning, "RetryAfterAdvised"));

        // Assert: trace tags
        Assert.Equal("transient", activity.GetTagItem(ExceptionMiddleware.FailureKindTag));
        Assert.Equal(SqliteBusy, activity.GetTagItem(ExceptionMiddleware.FailureCodeTag));

        // Assert: the request-completion event is still written at Error for a 5xx. This
        // documents that an Error-level alert still fires for a 503 (see RELIABILITY.md).
        var completion = Assert.Single(_factory.Logs.Events, e =>
            CapturingLogSink.CategoryOf(e) == "Serilog.AspNetCore.RequestLoggingMiddleware"
            && Scalar(e, "StatusCode") is 503);
        Assert.Equal(LogEventLevel.Error, completion.Level);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    private static object? Scalar(LogEvent logEvent, string property) =>
        logEvent.Properties.TryGetValue(property, out var value) && value is ScalarValue scalar ? scalar.Value : null;

    [Fact]
    public async Task UnexpectedException_StaysHttp500WithoutRetryAfter()
    {
        using var failure = _factory.DatabaseFailure.Arm(() => new InvalidOperationException("a bug, not a database outage"));

        using var response = await Client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Text."), Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.False(response.Headers.Contains("Retry-After"));
        await AssertGenericProblemAsync(response, 500);
    }

    [Fact]
    public async Task UnclassifiedDatabaseError_StaysHttp500WithoutRetryAfter()
    {
        using var failure = _factory.DatabaseFailure.Arm(() => new SqliteException("constraint failed", SqliteConstraint));

        using var response = await Client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Text."), Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.False(response.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task InjectedBusy_WithoutAToken_StillReturns401()
    {
        // Authorization runs before any database access, so the marker cannot weaken it.
        using var anonymous = _factory.CreateClient();
        using var failure = _factory.DatabaseFailure.Arm(Busy);

        using var response = await anonymous.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Text."), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void RetrySafeMarker_IsOnExactlyTheVerifiedEndpoints_AndNeverOnAuthentication()
    {
        // Arrange: the allowlist is part of the contract. A new endpoint, or a route group,
        // that gains the marker must be a deliberate, reviewed change to this list.
        _ = Client;
        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .ToList();

        // Act
        var marked = endpoints
            .Where(e => e.Metadata.GetMetadata<DatabaseRetrySafeMetadata>() is not null)
            .Select(Describe)
            .Order()
            .ToList();

        // Assert
        Assert.Equal(Verified.Order(), marked);
        Assert.DoesNotContain(endpoints, e =>
            e.RoutePattern.RawText!.StartsWith("/api/auth", StringComparison.Ordinal)
            && e.Metadata.GetMetadata<DatabaseRetrySafeMetadata>() is not null);
    }

    [Fact]
    public void RetrySafeMarker_DoesNotChangeTheAuthorizationOfMarkedWriteEndpoints()
    {
        _ = Client;
        var writes = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<DatabaseRetrySafeMetadata>() is not null)
            .Where(e => !Describe(e).StartsWith("GET ", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(5, writes.Count);
        Assert.All(writes, endpoint =>
            Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(),
                data => data.Policy == AuthorizationPolicies.CanEditQuotes));
    }

    private static string Describe(RouteEndpoint endpoint)
    {
        var method = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single();
        // "{id:int}" and "{id}" are the same route for this purpose.
        var pattern = System.Text.RegularExpressions.Regex.Replace(endpoint.RoutePattern.RawText!, @"\{(\w+):[^}]+\}", "{$1}");
        return $"{method} {pattern.TrimEnd('/')}";
    }

    private static HttpRequestMessage BuildRequest(string endpoint, int quoteId, int collectionId)
    {
        var (method, route) = endpoint.Split(' ', 2) is [var m, var r] ? (m, r) : throw new ArgumentException(endpoint);
        var url = route
            .Replace("{quoteId}", quoteId.ToString())
            .Replace("collections/{id}", $"collections/{collectionId}")
            .Replace("quotes/{id}", $"quotes/{quoteId}");
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        request.Content = endpoint switch
        {
            "POST /api/quotes" => JsonContent.Create(new CreateQuoteRequest("Ada", "Created while busy.")),
            "POST /api/collections" => JsonContent.Create(new CreateCollectionRequest("Created while busy")),
            "POST /api/collections/{id}/items" => JsonContent.Create(new AddCollectionItemRequest(quoteId)),
            _ => null
        };
        return request;
    }

    private static async Task AssertGenericProblemAsync(HttpResponseMessage response, int status)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains($"\"status\":{status}", body);
        foreach (var leak in new[] { "SQLite", "sqlite", "locked", "constraint", "bug, not", ".db" })
            Assert.DoesNotContain(leak, body);
    }

    private async Task<QuoteResponse> CreateQuoteAsync(string text)
    {
        using var response = await Client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", text), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct))!;
    }

    private async Task<CollectionResponse> CreateCollectionAsync(string name)
    {
        using var response = await Client.PostAsJsonAsync("/api/collections", new CreateCollectionRequest(name), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CollectionResponse>(Ct))!;
    }

    private async Task AddItemAsync(int collectionId, int quoteId)
    {
        using var response = await Client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new AddCollectionItemRequest(quoteId), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<List<QuoteResponse>> GetAllQuotesAsync()
    {
        using var response = await Client.GetAsync("/api/quotes?size=100", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct))!;
    }

    private async Task<(int Quotes, int Collections, int Items)> CountsAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var collections = await db.Collections.AsNoTracking().ToListAsync(Ct);
        return (
            await db.Quotes.IgnoreQueryFilters().CountAsync(Ct),
            collections.Count,
            collections.Sum(collection => collection.Items.Count));
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _factory.Dispose();
        return ValueTask.CompletedTask;
    }
}

// A real write lock held by another connection, with a short bounded wait (Default Timeout=1).
// Slower than the injected cases, so there is exactly one: it proves the real provider
// exception reaches the same 503 path, that the blocked write left no row, and that the
// service recovers when the lock is released. It says nothing about thread starvation:
// only one request is ever blocked here (see RELIABILITY.md).
public sealed class RealDatabaseLockTests : IAsyncLifetime
{
    private const int SqliteBusy = 5;
    private readonly QuotesApiFactory _factory = new() { UseFileDatabase = true, FileDatabaseTimeoutSeconds = 1 };
    private HttpClient? _client;

    private HttpClient Client => _client ?? throw new InvalidOperationException("InitializeAsync has not run.");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _client = await _factory.CreateAuthenticatedClientAsync(Ct);

    [Fact]
    public async Task WriteWhileAnotherConnectionHoldsTheWriteLock_Returns503ThenRecoversAfterRelease()
    {
        // Arrange: another connection takes SQLite's write lock.
        using var holder = new SqliteConnection(_factory.DatabaseConnectionString);
        holder.Open();
        Exec(holder, "BEGIN IMMEDIATE");

        // Act: the wait ends by itself after the 1 s Default Timeout.
        var waited = Stopwatch.StartNew();
        using var blocked = await Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Blocked by the lock."), Ct);
        waited.Stop();
        Exec(holder, "ROLLBACK");
        using var recovered = await Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Saved after the lock was released."), Ct);

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, blocked.StatusCode);
        Assert.Equal(ExceptionMarker, Assert.Single(blocked.Headers.GetValues("Retry-After")));
        // A lower bound only (no flaky upper bound): a 503 sooner than this would mean the
        // command never waited for the lock.
        Assert.True(waited.Elapsed >= TimeSpan.FromMilliseconds(500), $"Returned after {waited.Elapsed}.");
        var warning = Assert.Single(_factory.Logs.Events, e => CapturingLogSink.CategoryOf(e) == typeof(ExceptionMiddleware).FullName);
        Assert.Equal(SqliteBusy, Assert.IsType<int>(((ScalarValue)warning.Properties["DatabaseErrorCode"]).Value));
        Assert.Equal(HttpStatusCode.Created, recovered.StatusCode);

        using var list = await Client.GetAsync("/api/quotes?size=100", Ct);
        var quotes = (await list.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct))!;
        Assert.Equal("Saved after the lock was released.", Assert.Single(quotes).Text);
    }

    [Fact]
    public async Task ActiveReader_WithTheJournalModeEfCoreCreates_DoesNotBlockTheCommit()
    {
        // Characterisation of why commit-phase contention is not reachable in the default
        // setup: EF Core creates SQLite databases in WAL mode, where readers never block a
        // writer and the write lock is taken at BEGIN IMMEDIATE (so a busy lock fails there,
        // before the INSERT, which the real-lock test above covers). If EF Core's default
        // changes, this fails and the retry-safety notes must be revisited.
        Assert.Equal("wal", JournalMode());
        using var reader = new SqliteConnection(_factory.DatabaseConnectionString);
        reader.Open();
        Exec(reader, "BEGIN");
        Exec(reader, "SELECT COUNT(*) FROM Quotes");

        using var response = await Client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Committed despite a reader."), Ct);
        Exec(reader, "ROLLBACK");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Empty(_factory.CommandOutcomes.Failed);
        Assert.Equal(1L, Scalar(_factory.DatabaseConnectionString, "SELECT COUNT(*) FROM Quotes"));
    }

    [Fact]
    public async Task RollbackJournalMode_BusyWhileTheInsertCompletes_Returns503_LeavesNoRow_LeaksNoLock_AndRecovers()
    {
        // Arrange: TEST-ONLY setup, NOT the default journal mode. The file is switched to the
        // rollback journal, where a connection with an open read transaction holds a SHARED
        // lock. The INSERT is accepted (readers do not block a writer), but its commit needs
        // an exclusive lock and fails with SQLITE_BUSY. This shows what the API does IF a
        // commit fails that way; it does not claim that the default (WAL) setup can reach it.
        Assert.Equal("delete", JournalMode("PRAGMA journal_mode=DELETE"));
        using var reader = new SqliteConnection(_factory.DatabaseConnectionString);
        reader.Open();
        Exec(reader, "BEGIN");
        Exec(reader, "SELECT COUNT(*) FROM Quotes");

        // Act
        using var blocked = await Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Insert accepted, commit was blocked."), Ct);

        // Assert: the provider ACCEPTED the INSERT (its reader came back) and no command
        // failed outright, yet the request failed with SQLITE_BUSY. So the failure was not
        // in starting the statement: it came while the statement was being completed. With
        // a single INSERT EF Core opens no explicit transaction, so that completion is the
        // autocommit commit. (A stack trace of this failure ends in
        // SqliteDataReader.NextResult, after ExecuteReader returned.)
        Assert.Contains(_factory.CommandOutcomes.Executed, text => text.Contains("INSERT INTO \"Quotes\"", StringComparison.Ordinal));
        Assert.Empty(_factory.CommandOutcomes.Failed);

        // Assert: same client contract as any other classified busy failure
        Assert.Equal(HttpStatusCode.ServiceUnavailable, blocked.StatusCode);
        Assert.Equal(ExceptionMarker, Assert.Single(blocked.Headers.GetValues("Retry-After")));
        var warning = Assert.Single(_factory.Logs.Events, e => CapturingLogSink.CategoryOf(e) == typeof(ExceptionMiddleware).FullName);
        Assert.Equal(SqliteBusy, Assert.IsType<int>(((ScalarValue)warning.Properties["DatabaseErrorCode"]).Value));

        // Assert: the API left no lock behind. While the reader STILL holds its lock, another
        // writer can take the write lock; a leaked write lock or open transaction would make
        // this fail with SQLITE_BUSY after the 1 s wait.
        using (var probe = new SqliteConnection(_factory.DatabaseConnectionString))
        {
            probe.Open();
            Exec(probe, "BEGIN IMMEDIATE");
            Exec(probe, "ROLLBACK");
        }

        // Assert: no row was committed, read straight from the file (not through the API)...
        Exec(reader, "ROLLBACK");
        Assert.Equal(0L, Scalar(_factory.DatabaseConnectionString, "SELECT COUNT(*) FROM Quotes"));

        // ...no late write appears once the lock is gone, and the API works again.
        using var recovered = await Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Saved after the reader finished."), Ct);
        Assert.Equal(HttpStatusCode.Created, recovered.StatusCode);
        using var list = await Client.GetAsync("/api/quotes?size=100", Ct);
        var quotes = (await list.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct))!;
        Assert.Equal("Saved after the reader finished.", Assert.Single(quotes).Text);
        Assert.Equal(1L, Scalar(_factory.DatabaseConnectionString, "SELECT COUNT(*) FROM Quotes"));
    }

    private string JournalMode(string pragma = "PRAGMA journal_mode")
    {
        using var connection = new SqliteConnection(_factory.DatabaseConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = pragma;
        return (string)command.ExecuteScalar()!;
    }

    private static long Scalar(string connectionString, string sql)
    {
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    private static string ExceptionMarker => ExceptionMiddleware.RetryAfterSeconds.ToString();

    private static void Exec(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _factory.Dispose();
        return ValueTask.CompletedTask;
    }
}
