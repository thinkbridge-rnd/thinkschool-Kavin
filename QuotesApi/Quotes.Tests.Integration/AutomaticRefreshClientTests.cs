using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Client;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Integration;

// Day 2 fix: the client keeps the access token fresh on its own. Every test runs the real
// API in memory (real JWT validation, real refresh endpoint, real database) behind the real
// RefreshingAuthHandler. Server and client share the fake clock, except where a test
// freezes the client's clock to make the server reject a token the client still trusts.
public sealed class AutomaticRefreshClientTests : IAsyncDisposable
{
    // DELETE of a missing quote: 404 when the caller is authenticated, 401 when not.
    // DELETE is also an idempotent method, so the client may retry it after a refresh.
    private const string ProtectedUrl = "/api/quotes/999999";

    // Access tokens last 900 s; the client refreshes 30 s early. 880 s is inside that margin
    // but the token is still valid on the server.
    private static readonly TimeSpan NearExpiry = TimeSpan.FromSeconds(880);
    private static readonly TimeSpan PastExpiry = TimeSpan.FromMinutes(16);

    private readonly QuotesApiFactory _factory = QuotesApiFactory.ForCurrentTest();
    private readonly List<HttpClient> _clients = [];
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Expiry and automatic refresh ----

    [Fact]
    public async Task AccessToken_AfterFifteenMinutes_IsRejectedByTheServer()
    {
        using var plain = _factory.CreateClient();
        var login = await _factory.LoginAsync(plain, Ct);

        using var before = await SendRawDeleteAsync(plain, login.AccessToken);
        Assert.Equal(HttpStatusCode.NotFound, before.StatusCode); // authenticated

        _factory.Clock.Advance(TimeSpan.FromMinutes(15));
        using var after = await SendRawDeleteAsync(plain, login.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task ExpiredAccessToken_IsRefreshedAutomaticallyAndTheRequestSucceeds()
    {
        var session = await LoginSessionAsync();
        var first = session.Store.Current!;
        session.Time.Freeze();                   // the client still believes the token is fresh
        _factory.Clock.Advance(PastExpiry);      // the server knows it expired

        using var response = await session.Client.DeleteAsync(ProtectedUrl, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode); // authenticated, quote missing
        var seen = session.Spy.Seen;
        Assert.Equal(["DELETE", "refresh", "DELETE"], seen.Select(s => s.Label));
        Assert.Equal(first.AccessToken, seen[0].Bearer);
        Assert.NotEqual(first.AccessToken, seen[2].Bearer);
        Assert.Equal(session.Store.Current!.AccessToken, seen[2].Bearer);
    }

    [Fact]
    public async Task NearExpiryAccessToken_IsRefreshedBeforeTheRequestIsSent()
    {
        var session = await LoginSessionAsync();
        _factory.Clock.Advance(NearExpiry);

        using var response = await session.Client.DeleteAsync(ProtectedUrl, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(["refresh", "DELETE"], session.Spy.Seen.Select(s => s.Label)); // never saw a 401
    }

    [Fact]
    public async Task Refresh_StoresBothReplacementTokensAndTheServerRecordsTheChain()
    {
        var session = await LoginSessionAsync();
        var first = session.Store.Current!;
        _factory.Clock.Advance(NearExpiry);

        using var response = await session.Client.DeleteAsync(ProtectedUrl, Ct);

        var second = session.Store.Current!;
        Assert.NotEqual(first.AccessToken, second.AccessToken);
        Assert.NotEqual(first.RefreshToken, second.RefreshToken);
        Assert.Equal(_factory.Clock.UtcNow.AddSeconds(900), second.AccessTokenExpiresAt);

        var tokens = await GetAllTokensAsync();
        Assert.Equal(2, tokens.Count);
        var old = tokens.Single(t => t.Token == TokenService.HashRefreshToken(first.RefreshToken));
        var current = tokens.Single(t => t.Token == TokenService.HashRefreshToken(second.RefreshToken));
        Assert.NotNull(old.RevokedAt);
        Assert.Equal(current.Token, old.ReplacedByToken);
        Assert.Equal(old.FamilyId, current.FamilyId);
        Assert.Null(current.RevokedAt);
    }

    // ---- Single flight ----

    [Theory]
    [InlineData(true)]   // every request sees the token near expiry before sending
    [InlineData(false)]  // every request is rejected with 401 first
    public async Task ConcurrentRequestsWithAnExpiredToken_TriggerExactlyOneRefresh(bool proactive)
    {
        const int requests = 10;
        var session = await LoginSessionAsync();
        if (proactive)
        {
            _factory.Clock.Advance(NearExpiry);
        }
        else
        {
            session.Time.Freeze();
            _factory.Clock.Advance(PastExpiry);
        }

        var responses = await Task.WhenAll(Enumerable.Range(0, requests)
            .Select(_ => session.Client.DeleteAsync(ProtectedUrl, Ct)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.Equal(1, session.Spy.RefreshCalls);

        // One rotation, no reuse: two tokens, one still active, and none revoked by a reuse.
        var tokens = await GetAllTokensAsync();
        Assert.Equal(2, tokens.Count);
        Assert.Equal(1, tokens.Count(t => t.IsActive(_factory.Clock.UtcNow)));
        foreach (var response in responses)
            response.Dispose();
    }

    // ---- Reuse and family revocation ----

    [Fact]
    public async Task ReusedRefreshToken_RevokesTheFamilyAndTheLatestRefreshTokenBecomesUnusable()
    {
        var session = await LoginSessionAsync();
        var first = session.Store.Current!;
        _factory.Clock.Advance(NearExpiry);
        using var refreshed = await session.Client.DeleteAsync(ProtectedUrl, Ct); // client rotates t1 -> t2
        var second = session.Store.Current!;

        // Someone replays the replaced token t1: reuse detection revokes the whole family.
        using var plain = _factory.CreateClient();
        using var replay = await PostRefreshAsync(plain, first.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        // The latest token t2 was never replayed, yet it is now unusable.
        using var latest = await PostRefreshAsync(plain, second.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, latest.StatusCode);
        Assert.Equal(0, (await GetAllTokensAsync()).Count(t => t.IsActive(_factory.Clock.UtcNow)));

        // Family revocation does not invalidate JWT access tokens already issued: the access
        // token from t2's response still works until it expires. Only refreshing is cut off.
        using var stillValid = await SendRawDeleteAsync(plain, second.AccessToken);
        Assert.Equal(HttpStatusCode.NotFound, stillValid.StatusCode);

        // When that access token nears expiry the client tries t2, is rejected and needs a login.
        _factory.Clock.Advance(NearExpiry);
        await Assert.ThrowsAsync<LoginRequiredException>(() => session.Client.DeleteAsync(ProtectedUrl, Ct));
        Assert.Null(session.Store.Current);
    }

    // ---- Failure handling ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectedRefreshToken_RequiresLoginAndDoesNotLoop(bool proactive)
    {
        var session = await LoginSessionAsync();
        var refreshToken = session.Store.Current!.RefreshToken;
        using var plain = _factory.CreateClient();
        (await plain.PostAsJsonAsync("/api/auth/logout", new RefreshTokenRequest(refreshToken), Ct)).Dispose();

        if (proactive)
        {
            _factory.Clock.Advance(NearExpiry);
        }
        else
        {
            session.Time.Freeze();
            _factory.Clock.Advance(PastExpiry);
        }

        var ex = await Assert.ThrowsAsync<LoginRequiredException>(() => session.Client.DeleteAsync(ProtectedUrl, Ct));
        Assert.Null(session.Store.Current);
        Assert.Equal(1, session.Spy.RefreshCalls);
        Assert.Equal(proactive ? 0 : 1, session.Spy.Count("DELETE")); // reactive: one 401, never a second try
        Assert.DoesNotContain(refreshToken, ex.ToString());

        // The next call fails at once, without contacting the server again.
        var before = session.Spy.Seen.Count;
        await Assert.ThrowsAsync<LoginRequiredException>(() => session.Client.DeleteAsync(ProtectedUrl, Ct));
        Assert.Equal(before, session.Spy.Seen.Count);
    }

    public enum RefreshFailureMode
    {
        NetworkErrorBeforeSending,
        ResponseLostAfterTheServerRotated,
        ServerError500,
        MalformedBody,
        Timeout
    }

    [Theory]
    [InlineData(RefreshFailureMode.NetworkErrorBeforeSending)]
    [InlineData(RefreshFailureMode.ResponseLostAfterTheServerRotated)]
    [InlineData(RefreshFailureMode.ServerError500)]
    [InlineData(RefreshFailureMode.MalformedBody)]
    [InlineData(RefreshFailureMode.Timeout)]
    public async Task AmbiguousRefreshFailure_NeverPresentsThePossiblyConsumedRefreshTokenAgain(RefreshFailureMode mode)
    {
        var session = await LoginSessionAsync(
            refreshTimeout: mode == RefreshFailureMode.Timeout ? TimeSpan.FromMilliseconds(200) : null);
        var first = session.Store.Current!;
        _factory.Clock.Advance(NearExpiry);
        session.Spy.Fail(mode);

        var ex = await Assert.ThrowsAsync<TokenRefreshFailedException>(() => session.Client.DeleteAsync(ProtectedUrl, Ct));

        Assert.DoesNotContain(first.RefreshToken, ex.ToString());
        Assert.DoesNotContain(first.RefreshToken, session.Store.Current!.ToString());
        Assert.Equal(0, session.Spy.Count("DELETE"));

        // The next request must not send the same refresh token again: that would be reuse
        // if the server already rotated it. The session needs a new login instead.
        session.Spy.Fail(null);
        await Assert.ThrowsAsync<LoginRequiredException>(() => session.Client.DeleteAsync(ProtectedUrl, Ct));
        Assert.Equal(1, session.Spy.RefreshCalls);
        Assert.Null(session.Store.Current);

        // The client caused no reuse: every revoked token on the server was rotated, none revoked as reuse.
        Assert.All(await GetAllTokensAsync(), t => Assert.True(t.RevokedAt is null || t.ReplacedByToken is not null));
    }

    [Fact]
    public async Task Post_AfterA401_IsNotReplayed()
    {
        var session = await LoginSessionAsync();
        session.Time.Freeze();
        _factory.Clock.Advance(PastExpiry);

        using var response = await session.Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "A quote."), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(1, session.Spy.Count("POST"));
        Assert.Equal(0, session.Spy.RefreshCalls);
        Assert.Equal(0, await CountQuotesAsync());
    }

    [Fact]
    public async Task Post_WithANearExpiryToken_RefreshesFirstThenSendsOnce()
    {
        var session = await LoginSessionAsync();
        _factory.Clock.Advance(NearExpiry);

        using var response = await session.Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "A quote."), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(["refresh", "POST"], session.Spy.Seen.Select(s => s.Label));
        Assert.Equal(1, await CountQuotesAsync());
    }

    [Fact]
    public async Task Request_ToAnotherHost_IsRefusedAndNoTokenIsSent()
    {
        var session = await LoginSessionAsync();
        var before = session.Spy.Seen.Count;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.Client.DeleteAsync("http://evil.example/api/quotes/1", Ct));

        Assert.Equal(before, session.Spy.Seen.Count);
    }

    [Fact]
    public void Options_ForAPlainHttpNonLoopbackAddress_AreRejected()
    {
        var options = new RefreshingAuthOptions { BaseAddress = new Uri("http://api.example.com") };

        Assert.Throws<ArgumentException>(() => new RefreshingAuthHandler(new InMemoryTokenStore(), options));
    }

    // ---- Cancellation ----

    [Fact]
    public async Task Cancellation_BeforeTheCall_ThrowsAndKeepsTheSession()
    {
        var session = await LoginSessionAsync();
        var kept = session.Store.Current;
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => session.Client.DeleteAsync(ProtectedUrl, cts.Token));

        Assert.Same(kept, session.Store.Current);
        Assert.Equal(0, session.Spy.RefreshCalls);
    }

    [Fact]
    public async Task Cancellation_WhileWaitingBehindARefresh_ThrowsWithoutStartingASecondRefresh()
    {
        var session = await LoginSessionAsync();
        _factory.Clock.Advance(NearExpiry);
        session.Spy.HoldRefresh();

        var leader = session.Client.DeleteAsync(ProtectedUrl, Ct);
        await session.Spy.RefreshStarted.WaitAsync(Ct);

        using var cts = new CancellationTokenSource();
        var waiter = session.Client.DeleteAsync(ProtectedUrl, cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);

        session.Spy.ReleaseRefresh();
        using var leaderResponse = await leader;
        Assert.Equal(HttpStatusCode.NotFound, leaderResponse.StatusCode);
        Assert.Equal(1, session.Spy.RefreshCalls);
    }

    [Fact]
    public async Task Cancellation_WhileTheRefreshIsInFlight_StillStoresTheRotatedPair()
    {
        // Abandoning the refresh would lose the new refresh token the server just issued.
        var session = await LoginSessionAsync();
        var first = session.Store.Current!;
        _factory.Clock.Advance(NearExpiry);
        session.Spy.HoldRefresh();
        using var cts = new CancellationTokenSource();

        var call = session.Client.DeleteAsync(ProtectedUrl, cts.Token);
        await session.Spy.RefreshStarted.WaitAsync(Ct);
        await cts.CancelAsync();
        session.Spy.ReleaseRefresh();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        var stored = session.Store.Current!;
        Assert.NotEqual(first.RefreshToken, stored.RefreshToken);
        var active = (await GetAllTokensAsync()).Single(t => t.IsActive(_factory.Clock.UtcNow));
        Assert.Equal(TokenService.HashRefreshToken(stored.RefreshToken), active.Token);
    }

    // ---- Helpers ----

    private async Task<Session> LoginSessionAsync(TimeSpan? refreshTimeout = null)
    {
        await _factory.EnsureTestUserAsync(Ct);
        var spy = new RecordingHandler(_factory.Server.CreateHandler());
        var time = new ClockTimeProvider(_factory.Clock);
        var store = new InMemoryTokenStore();
        var options = new RefreshingAuthOptions
        {
            BaseAddress = _factory.Server.BaseAddress,
            TimeProvider = time,
            RefreshTimeout = refreshTimeout ?? TimeSpan.FromSeconds(15)
        };
        var client = new HttpClient(new RefreshingAuthHandler(store, options, spy)) { BaseAddress = _factory.Server.BaseAddress };
        _clients.Add(client);

        await QuotesApiLogin.LoginAsync(client, store, time, QuotesApiFactory.TestUserEmail, _factory.TestUserPassword, Ct);
        spy.Clear(); // only what happens after login is interesting
        return new Session(client, store, spy, time);
    }

    private static Task<HttpResponseMessage> SendRawDeleteAsync(HttpClient client, string accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, ProtectedUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client.SendAsync(request, Ct);
    }

    private static Task<HttpResponseMessage> PostRefreshAsync(HttpClient client, string refreshToken) =>
        client.PostAsJsonAsync("/api/auth/refresh", new RefreshTokenRequest(refreshToken), Ct);

    private async Task<List<RefreshToken>> GetAllTokensAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        return await db.RefreshTokens.AsNoTracking().OrderBy(t => t.Id).ToListAsync(Ct);
    }

    private async Task<int> CountQuotesAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        return await db.Quotes.CountAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients)
            client.Dispose();
        await _factory.DisposeAsync();
    }

    private sealed record Session(HttpClient Client, InMemoryTokenStore Store, RecordingHandler Spy, ClockTimeProvider Time);

    // Reads the same fake clock as the server, unless frozen to simulate a client whose
    // clock lags behind the server's.
    private sealed class ClockTimeProvider(FakeClock clock) : TimeProvider
    {
        private DateTimeOffset? _frozen;
        public void Freeze() => _frozen = clock.UtcNow;
        public override DateTimeOffset GetUtcNow() => _frozen ?? clock.UtcNow;
    }

    private sealed record SeenRequest(string Label, string? Bearer);

    // Sits between the client handler and the in-memory server: records what is sent, and
    // can hold or fail the refresh call.
    private sealed class RecordingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private readonly Lock _lock = new();
        private readonly List<SeenRequest> _seen = [];
        private readonly TaskCompletionSource _refreshStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource? _hold;

        public Task RefreshStarted => _refreshStarted.Task;
        private RefreshFailureMode? _failure;

        public IReadOnlyList<SeenRequest> Seen { get { lock (_lock) return [.. _seen]; } }
        public int RefreshCalls => Count("refresh");
        public int Count(string label) => Seen.Count(s => s.Label == label);
        public void Clear() { lock (_lock) _seen.Clear(); }
        public void Fail(RefreshFailureMode? mode)
        {
            _failure = mode;
            if (mode == RefreshFailureMode.Timeout)
                HoldRefresh();
        }

        public void HoldRefresh() => _hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void ReleaseRefresh() => _hold?.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var isRefresh = request.RequestUri!.AbsolutePath == "/api/auth/refresh";
            var label = isRefresh ? "refresh" : request.Method.Method;
            lock (_lock) _seen.Add(new SeenRequest(label, request.Headers.Authorization?.Parameter));

            if (isRefresh)
            {
                _refreshStarted.TrySetResult();
                if (_failure == RefreshFailureMode.NetworkErrorBeforeSending)
                    throw new HttpRequestException("connection refused");
                if (_failure == RefreshFailureMode.ServerError500)
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                if (_hold is not null)
                    await _hold.Task.WaitAsync(ct);

                var response = await base.SendAsync(request, ct);
                if (_failure == RefreshFailureMode.ResponseLostAfterTheServerRotated)
                {
                    response.Dispose();
                    throw new HttpRequestException("connection reset");
                }

                if (_failure == RefreshFailureMode.MalformedBody)
                    response.Content = new StringContent("{not json");
                return response;
            }

            return await base.SendAsync(request, ct);
        }
    }
}
