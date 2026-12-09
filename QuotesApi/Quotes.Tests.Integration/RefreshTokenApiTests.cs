using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Integration;

public sealed class RefreshTokenApiTests : IAsyncDisposable
{
    private static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(7);

    private readonly QuotesApiFactory _factory = QuotesApiFactory.ForCurrentTest();
    private HttpClient? _client;

    private HttpClient Client => _client ??= _factory.CreateClient();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Login ----

    [Fact]
    public async Task Login_StoresOnlyTheSha256HashOfTheRefreshToken()
    {
        var login = await LoginAsync();

        var stored = Assert.Single(await GetAllTokensAsync());
        Assert.Equal(TokenService.HashRefreshToken(login.RefreshToken), stored.Token);
        Assert.Matches("^[0-9A-F]{64}$", stored.Token);
        Assert.NotEqual(login.RefreshToken, stored.Token);
        Assert.Equal((await GetTestUserAsync()).Id, stored.UserId);
        Assert.Equal(_factory.Clock.UtcNow + RefreshLifetime, stored.ExpiresAt);
        Assert.Null(stored.RevokedAt);
        Assert.Null(stored.ReplacedByToken);

        // The raw token appears nowhere in the table.
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var rawMatches = await db.Database.SqlQuery<int>(
            $"SELECT COUNT(*) AS Value FROM RefreshTokens WHERE Token = {login.RefreshToken} OR ReplacedByToken = {login.RefreshToken}")
            .SingleAsync(Ct);
        Assert.Equal(0, rawMatches);
    }

    [Fact]
    public async Task EachLogin_StartsItsOwnFamily()
    {
        await LoginAsync();
        await LoginAsync();

        var tokens = await GetAllTokensAsync();
        Assert.Equal(2, tokens.Count);
        Assert.NotEqual(tokens[0].FamilyId, tokens[1].FamilyId);
    }

    // ---- Refresh ----

    [Fact]
    public async Task Refresh_WithValidToken_ReturnsANewWorkingTokenPair()
    {
        var login = await LoginAsync();
        _factory.Clock.Advance(TimeSpan.FromHours(1)); // the first access token has expired

        using var response = await RefreshAsync(login.RefreshToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(["access_token", "refresh_token", "expires_in"],
            json.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.Equal(900, json.RootElement.GetProperty("expires_in").GetInt32());

        var refreshed = json.Deserialize<LoginResponse>()!;
        Assert.NotEqual(login.RefreshToken, refreshed.RefreshToken);
        Assert.NotEqual(login.AccessToken, refreshed.AccessToken);

        using var create = await PostQuoteAsync(refreshed.AccessToken);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
    }

    [Fact]
    public async Task Refresh_RevokesTheOldTokenAndRecordsTheReplacementHash()
    {
        var login = await LoginAsync();
        _factory.Clock.Advance(TimeSpan.FromDays(2));
        var refreshTime = _factory.Clock.UtcNow;

        var refreshed = await RefreshOkAsync(login.RefreshToken);

        var old = await GetTokenAsync(login.RefreshToken);
        var replacement = await GetTokenAsync(refreshed.RefreshToken);
        Assert.Equal(refreshTime, old.RevokedAt);
        Assert.Equal(TokenService.HashRefreshToken(refreshed.RefreshToken), old.ReplacedByToken);
        Assert.Equal(old.FamilyId, replacement.FamilyId);
        Assert.Null(replacement.RevokedAt);
        // Sliding expiry: every replacement gets a full new lifetime.
        Assert.Equal(refreshTime + RefreshLifetime, replacement.ExpiresAt);
    }

    [Fact]
    public async Task Refresh_WithUnknownToken_Returns401AndChangesNothing()
    {
        var login = await LoginAsync();

        // Well-formed (32 random bytes, Base64Url) but never issued.
        using var response = await RefreshAsync(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)));

        await AssertInvalidRefreshTokenAsync(response);
        Assert.Null((await GetTokenAsync(login.RefreshToken)).RevokedAt);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"refresh_token\":\"  \"}")]
    public async Task RefreshAndLogout_WithoutAToken_Return400(string body)
    {
        foreach (var path in new[] { "/api/auth/refresh", "/api/auth/logout" })
        {
            using var content = new StringContent(body, MediaTypeHeaderValue.Parse("application/json"));
            using var response = await Client.PostAsync(path, content, Ct);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("refresh_token", await response.Content.ReadAsStringAsync(Ct));
        }
    }

    [Fact]
    public async Task Refresh_WithExpiredToken_Returns401WithoutRevokingTheFamily()
    {
        var login = await LoginAsync();
        _factory.Clock.Advance(RefreshLifetime); // exactly at expiry: expired

        using var response = await RefreshAsync(login.RefreshToken);

        await AssertInvalidRefreshTokenAsync(response);
        // Expiry is not reuse: the token was never replaced, so nothing is revoked.
        Assert.Null((await GetTokenAsync(login.RefreshToken)).RevokedAt);
    }

    [Fact]
    public async Task Refresh_OneTickBeforeExpiry_Succeeds()
    {
        var login = await LoginAsync();
        _factory.Clock.Advance(RefreshLifetime - TimeSpan.FromTicks(1));

        await RefreshOkAsync(login.RefreshToken);
    }

    // ---- Logout ----

    [Fact]
    public async Task Logout_RevokesTheRefreshTokenAndIsRepeatable()
    {
        var login = await LoginAsync();

        using (var logout = await LogoutAsync(login.RefreshToken))
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        var stored = await GetTokenAsync(login.RefreshToken);
        Assert.Equal(_factory.Clock.UtcNow, stored.RevokedAt);
        Assert.Null(stored.ReplacedByToken);

        using (var refresh = await RefreshAsync(login.RefreshToken))
            await AssertInvalidRefreshTokenAsync(refresh);

        using (var again = await LogoutAsync(login.RefreshToken))
            Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        using (var unknown = await LogoutAsync("not-a-real-token"))
            Assert.Equal(HttpStatusCode.NoContent, unknown.StatusCode);
    }

    [Fact]
    public async Task Logout_DoesNotRevokeAccessTokensAlreadyIssued()
    {
        var login = await LoginAsync();
        (await LogoutAsync(login.RefreshToken)).Dispose();

        // Access tokens are stateless JWTs: they stay valid until they expire.
        using var create = await PostQuoteAsync(login.AccessToken);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
    }

    // ---- Reuse detection ----

    [Fact]
    public async Task Reuse_OfAReplacedToken_RevokesTheEntireFamilyAndPreservesTheChain()
    {
        var login = await LoginAsync();                                 // t1
        _factory.Clock.Advance(TimeSpan.FromMinutes(10));
        var second = await RefreshOkAsync(login.RefreshToken);          // t1 -> t2
        _factory.Clock.Advance(TimeSpan.FromMinutes(10));
        var third = await RefreshOkAsync(second.RefreshToken);          // t2 -> t3
        _factory.Clock.Advance(TimeSpan.FromMinutes(10));
        var before = await GetAllTokensAsync();

        using var reuse = await RefreshAsync(login.RefreshToken);       // t1 again

        await AssertInvalidRefreshTokenAsync(reuse);
        var after = await GetAllTokensAsync();
        Assert.Equal(3, after.Count);
        Assert.All(after, token => Assert.NotNull(token.RevokedAt));

        // Tokens that were already revoked keep their timestamps and replacement links.
        foreach (var token in before.Where(token => token.RevokedAt is not null))
        {
            var now = after.Single(t => t.Id == token.Id);
            Assert.Equal(token.RevokedAt, now.RevokedAt);
            Assert.Equal(token.ReplacedByToken, now.ReplacedByToken);
        }

        var latest = after.Single(t => t.Token == TokenService.HashRefreshToken(third.RefreshToken));
        Assert.Equal(_factory.Clock.UtcNow, latest.RevokedAt);
        Assert.Null(latest.ReplacedByToken);
    }

    [Fact]
    public async Task Reuse_ThenTheLatestTokenIsRejected()
    {
        var login = await LoginAsync();
        var latest = await RefreshOkAsync(login.RefreshToken);

        (await RefreshAsync(login.RefreshToken)).Dispose(); // reuse detected

        using var response = await RefreshAsync(latest.RefreshToken);
        await AssertInvalidRefreshTokenAsync(response);
        Assert.Equal(0, await CountActiveTokensAsync());
    }

    [Fact]
    public async Task Reuse_OfAnExpiredReplacedToken_StillRevokesItsActiveDescendants()
    {
        var login = await LoginAsync();                                 // t1 expires at day 7
        _factory.Clock.Advance(TimeSpan.FromDays(6));
        var descendant = await RefreshOkAsync(login.RefreshToken);      // t2 expires at day 13
        _factory.Clock.Advance(TimeSpan.FromDays(2));                   // day 8: t1 expired, t2 active
        Assert.True((await GetTokenAsync(login.RefreshToken)).IsExpired(_factory.Clock.UtcNow));
        Assert.True((await GetTokenAsync(descendant.RefreshToken)).IsActive(_factory.Clock.UtcNow));

        using var reuse = await RefreshAsync(login.RefreshToken);

        await AssertInvalidRefreshTokenAsync(reuse);
        Assert.Equal(_factory.Clock.UtcNow, (await GetTokenAsync(descendant.RefreshToken)).RevokedAt);
        using var latest = await RefreshAsync(descendant.RefreshToken);
        await AssertInvalidRefreshTokenAsync(latest);
    }

    [Fact]
    public async Task Reuse_InOneSession_LeavesTheUsersOtherSessionsUnaffected()
    {
        var phone = await LoginAsync();
        var laptop = await LoginAsync();
        await RefreshOkAsync(phone.RefreshToken);

        (await RefreshAsync(phone.RefreshToken)).Dispose(); // reuse in the phone session

        Assert.Null((await GetTokenAsync(laptop.RefreshToken)).RevokedAt);
        var refreshed = await RefreshOkAsync(laptop.RefreshToken);
        Assert.Equal(
            (await GetTokenAsync(laptop.RefreshToken)).FamilyId,
            (await GetTokenAsync(refreshed.RefreshToken)).FamilyId);
    }

    [Fact]
    public async Task Reuse_IsLoggedAsASecurityEventWithoutTokensOrHashes()
    {
        await using var factory = new QuotesApiFactory { CaptureAllLogs = true };
        using var client = factory.CreateClient();
        var login = await factory.LoginAsync(client, Ct);
        var latest = await RefreshOkWithAsync(client, login.RefreshToken);

        (await RefreshWithAsync(client, login.RefreshToken)).Dispose();

        RefreshToken stored;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
            stored = await db.RefreshTokens.SingleAsync(t => t.ReplacedByToken != null, Ct);
        }

        var entries = factory.Logs.Entries;
        var securityEvent = Assert.Single(entries, entry =>
            entry.Category == typeof(RefreshTokenService).FullName && entry.Text.Contains("reuse detected"));
        Assert.Contains($"UserId={stored.UserId}", securityEvent.Text);
        Assert.Contains($"FamilyId={stored.FamilyId}", securityEvent.Text);
        Assert.Contains("RevokedCount=1", securityEvent.Text);

        string[] secrets =
        [
            login.RefreshToken, latest.RefreshToken, login.AccessToken, latest.AccessToken,
            TokenService.HashRefreshToken(login.RefreshToken), TokenService.HashRefreshToken(latest.RefreshToken),
            factory.TestUserPassword, Convert.ToBase64String(factory.SigningKey)
        ];
        foreach (var (category, text) in entries)
        foreach (var secret in secrets)
            Assert.False(text.Contains(secret, StringComparison.OrdinalIgnoreCase), $"A secret was logged by {category}.");
    }

    // ---- Concurrency ----

    [Fact]
    [FileDatabase("Concurrent requests write on separate connections; the result must reflect SQLite's database write lock, as in production, not shared-cache table locking.")]
    public async Task ConcurrentRefreshes_WithTheSameToken_OneSucceedsOneDetectsReuseAndNoActiveTokenRemains()
    {
        var login = await LoginAsync();
        var familyId = (await GetTokenAsync(login.RefreshToken)).FamilyId;
        using var start = new ManualResetEventSlim(false);

        var requests = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            start.Wait(Ct);
            using var response = await RefreshAsync(login.RefreshToken);
            return response.StatusCode;
        }, Ct)).ToArray();
        start.Set();
        var statuses = await Task.WhenAll(requests);

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Unauthorized], statuses.Order());

        var family = (await GetAllTokensAsync()).Where(t => t.FamilyId == familyId).ToList();
        Assert.Equal(2, family.Count); // the original and exactly one replacement
        Assert.Equal(0, family.Count(t => t.IsActive(_factory.Clock.UtcNow)));
    }

    [Fact]
    [FileDatabase("Asserts SQLite's database write lock between connections (SQLITE_BUSY), as in production; a shared-cache in-memory database uses table locks (SQLITE_LOCKED).")]
    public async Task WriteTransaction_HoldsTheSqliteWriteLockBeforeTheTokenIsRead()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IRefreshTokenRepository>();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();

        await using (var transaction = await repository.BeginWriteTransactionAsync(Ct))
        {
            // Nothing has been read or written yet, but another connection already
            // cannot start writing: BEGIN IMMEDIATE took the lock.
            var busy = Assert.Throws<SqliteException>(() => TryBeginWrite(db.Database.GetConnectionString()!));
            Assert.Equal(5, busy.SqliteErrorCode); // SQLITE_BUSY

            await transaction.RollbackAsync(Ct);
        }

        TryBeginWrite(db.Database.GetConnectionString()!); // free again after rollback
    }

    [Fact]
    public async Task ConcurrencyConflict_RechecksFreshStateAndRotatesWhenTheTokenIsStillActive()
    {
        var login = await LoginAsync();
        _factory.SimulateConcurrencyConflictOnNextSave();

        var refreshed = await RefreshOkAsync(login.RefreshToken);

        var tokens = await GetAllTokensAsync();
        Assert.Equal(2, tokens.Count); // the failed attempt was rolled back
        Assert.Equal(TokenService.HashRefreshToken(refreshed.RefreshToken),
            (await GetTokenAsync(login.RefreshToken)).ReplacedByToken);
    }

    [Fact]
    public async Task ConcurrencyConflict_WhenTheTokenWasReplacedMeanwhile_DetectsReuseAndRevokesTheFamily()
    {
        var login = await LoginAsync();
        var competingHash = TokenService.HashRefreshToken("competing-request-token");
        _factory.SimulateConcurrencyConflictOnNextSave(async () =>
        {
            // Another request rotates the same token while ours is rolled back.
            await using var scope = _factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
            var loginHash = TokenService.HashRefreshToken(login.RefreshToken);
            var token = await db.RefreshTokens.SingleAsync(t => t.Token == loginHash, Ct);
            var now = _factory.Clock.UtcNow;
            db.RefreshTokens.Add(token.Rotate(competingHash, now, now + RefreshLifetime));
            await db.SaveChangesAsync(Ct);
        });

        using var response = await RefreshAsync(login.RefreshToken);

        await AssertInvalidRefreshTokenAsync(response);
        var tokens = await GetAllTokensAsync();
        Assert.Equal(2, tokens.Count);
        Assert.Equal(competingHash, tokens.Single(t => t.Token == TokenService.HashRefreshToken(login.RefreshToken)).ReplacedByToken);
        Assert.NotNull(tokens.Single(t => t.Token == competingHash).RevokedAt);
        Assert.Equal(0, await CountActiveTokensAsync());
    }

    // ---- Helpers ----

    private Task<LoginResponse> LoginAsync() => _factory.LoginAsync(Client, Ct);

    private Task<HttpResponseMessage> RefreshAsync(string refreshToken) => RefreshWithAsync(Client, refreshToken);

    private static Task<HttpResponseMessage> RefreshWithAsync(HttpClient client, string refreshToken) =>
        client.PostAsJsonAsync("/api/auth/refresh", new RefreshTokenRequest(refreshToken), Ct);

    private Task<LoginResponse> RefreshOkAsync(string refreshToken) => RefreshOkWithAsync(Client, refreshToken);

    private static async Task<LoginResponse> RefreshOkWithAsync(HttpClient client, string refreshToken)
    {
        using var response = await RefreshWithAsync(client, refreshToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<LoginResponse>(Ct))!;
    }

    private Task<HttpResponseMessage> LogoutAsync(string refreshToken) =>
        Client.PostAsJsonAsync("/api/auth/logout", new RefreshTokenRequest(refreshToken), Ct);

    private Task<HttpResponseMessage> PostQuoteAsync(string accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new CreateQuoteRequest("Ada", "A protected quote."))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return Client.SendAsync(request, Ct);
    }

    private static async Task AssertInvalidRefreshTokenAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Invalid refresh token.", json.RootElement.GetProperty("detail").GetString());
    }

    private async Task<List<RefreshToken>> GetAllTokensAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        return await db.RefreshTokens.AsNoTracking().OrderBy(t => t.Id).ToListAsync(Ct);
    }

    private async Task<RefreshToken> GetTokenAsync(string rawToken)
    {
        var hash = TokenService.HashRefreshToken(rawToken);
        return (await GetAllTokensAsync()).Single(t => t.Token == hash);
    }

    private async Task<int> CountActiveTokensAsync() =>
        (await GetAllTokensAsync()).Count(t => t.IsActive(_factory.Clock.UtcNow));

    private async Task<User> GetTestUserAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        return await db.Users.SingleAsync(Ct);
    }

    // Opens a separate connection that waits at most 1 second for the write lock.
    private static void TryBeginWrite(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString) { DefaultTimeout = 1 };
        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "BEGIN IMMEDIATE; ROLLBACK;";
        command.ExecuteNonQuery();
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        await _factory.DisposeAsync();
    }
}
