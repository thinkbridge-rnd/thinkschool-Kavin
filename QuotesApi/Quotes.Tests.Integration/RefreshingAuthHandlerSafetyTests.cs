using System.Net;
using System.Text;
using QuotesApi.Client;
using Xunit;

namespace Quotes.Tests.Integration;

// Client-only tests against a scripted server: replay safety, TRACE and redirects need
// responses (a 401 on PUT, a 307 to another host) that the real API never produces.
public sealed class RefreshingAuthHandlerSafetyTests
{
    private static readonly Uri Api = new("http://localhost:5000");
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Replay safety (PUT and DELETE) ----

    [Fact]
    public async Task Put_WithASmallBody_IsReplayedOnceWithTheSameBodyAndTheNewToken()
    {
        var server = new ScriptedServer();
        using var client = CreateClient(server, out _);

        using var response = await client.PutAsync("/api/things/1", new StringContent("payload", Encoding.UTF8, "text/plain"), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["PUT old payload", "POST /api/auth/refresh", "PUT new payload"], server.Log);
    }

    [Fact]
    public async Task Delete_ThatKeepsGetting401_IsRetriedExactlyOnce()
    {
        var server = new ScriptedServer { AlwaysUnauthorized = true };
        using var client = CreateClient(server, out _);

        using var response = await client.DeleteAsync("/api/things/1", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(2, server.Count("DELETE"));
        Assert.Equal(1, server.Count("POST /api/auth/refresh"));
    }

    [Fact]
    public async Task Put_WithAStreamingBodyOfUnknownLength_IsSentOnceAndNotReplayed()
    {
        var server = new ScriptedServer();
        using var client = CreateClient(server, out _);
        using var content = new StreamContent(new NonSeekableStream("payload"));

        using var response = await client.PutAsync("/api/things/1", content, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(1, server.Count("PUT"));
        Assert.Equal(0, server.Count("POST /api/auth/refresh"));
    }

    [Fact]
    public async Task Put_WithABodyOverTheReplayLimit_IsSentOnceAndNotReplayed()
    {
        var server = new ScriptedServer();
        using var client = CreateClient(server, out _);
        using var content = new ByteArrayContent(new byte[1024 * 1024 + 1]);

        using var response = await client.PutAsync("/api/things/1", content, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(1, server.Count("PUT"));
        Assert.Equal(0, server.Count("POST /api/auth/refresh"));
    }

    // ---- TRACE ----

    [Fact]
    public async Task Trace_IsRejectedBeforeAnythingIsSent()
    {
        var server = new ScriptedServer();
        using var client = CreateClient(server, out var store);

        await Assert.ThrowsAsync<NotSupportedException>(
            () => client.SendAsync(new HttpRequestMessage(HttpMethod.Trace, "/api/things/1"), Ct));

        Assert.Empty(server.Log);
        Assert.NotNull(store.Current);
    }

    // ---- Redirects ----

    [Fact]
    public async Task CrossOriginRedirect_OnAProtectedRequest_IsNotFollowedAndNoTokenLeaves()
    {
        var server = new ScriptedServer { RedirectApiTo = "http://evil.example/steal" };
        using var client = CreateClient(server, out _);

        using var response = await client.DeleteAsync("/api/things/1", Ct);

        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode); // handed back, not followed
        Assert.Equal(["DELETE old"], server.Log);
        Assert.DoesNotContain(server.Hosts, host => host == "evil.example");
    }

    [Fact]
    public async Task CrossOriginRedirect_OnTheRefreshCall_IsNotFollowedAndTheRefreshBodyNeverLeaves()
    {
        var server = new ScriptedServer { RedirectRefreshTo = "http://evil.example/steal" };
        using var client = CreateClient(server, out var store);

        await Assert.ThrowsAsync<TokenRefreshFailedException>(() => client.DeleteAsync("/api/things/1", Ct));

        Assert.Equal(["DELETE old", "POST /api/auth/refresh"], server.Log);
        Assert.DoesNotContain(server.Hosts, host => host == "evil.example");
        Assert.True(store.Current!.RefreshUncertain);
    }

    [Fact]
    public void InnerHandler_ThatFollowsRedirects_IsRejected()
    {
        var options = new RefreshingAuthOptions { BaseAddress = Api };
        var store = new InMemoryTokenStore();

        Assert.Throws<ArgumentException>(() => new RefreshingAuthHandler(store, options, new SocketsHttpHandler()));
        Assert.Throws<ArgumentException>(() => new RefreshingAuthHandler(store, options, new HttpClientHandler()));
        Assert.Throws<ArgumentException>(() => new RefreshingAuthHandler(
            store, options, new PassThroughHandler(new SocketsHttpHandler { AllowAutoRedirect = true })));

        using var safe = new RefreshingAuthHandler(store, options, new SocketsHttpHandler { AllowAutoRedirect = false });
        using var defaultHandler = new RefreshingAuthHandler(store, options);
    }

    // ---- Helpers ----

    private static HttpClient CreateClient(ScriptedServer server, out InMemoryTokenStore store)
    {
        store = new InMemoryTokenStore();
        store.Set(new TokenPair("old", "refresh-1", Now.AddMinutes(15)));
        var options = new RefreshingAuthOptions { BaseAddress = Api, TimeProvider = new FixedTimeProvider() };
        return new HttpClient(new RefreshingAuthHandler(store, options, server)) { BaseAddress = Api };
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class PassThroughHandler(HttpMessageHandler inner) : DelegatingHandler(inner);

    // The server rejects the token "old" with 401 and accepts anything else.
    private sealed class ScriptedServer : HttpMessageHandler
    {
        private readonly Lock _lock = new();
        private readonly List<string> _log = [];
        private readonly List<string> _hosts = [];

        public bool AlwaysUnauthorized { get; init; }
        public string? RedirectApiTo { get; init; }
        public string? RedirectRefreshTo { get; init; }

        public IReadOnlyList<string> Log { get { lock (_lock) return [.. _log]; } }
        public IReadOnlyList<string> Hosts { get { lock (_lock) return [.. _hosts]; } }
        public int Count(string prefix) => Log.Count(entry => entry.StartsWith(prefix, StringComparison.Ordinal));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
            var bearer = request.Headers.Authorization?.Parameter;
            var isRefresh = path == "/api/auth/refresh";

            lock (_lock)
            {
                _hosts.Add(request.RequestUri.Host);
                _log.Add(isRefresh ? $"POST {path}" : $"{request.Method} {bearer}{(body.Length > 0 ? " " + body : "")}");
            }

            if (isRefresh)
            {
                return RedirectRefreshTo is not null
                    ? Redirect(RedirectRefreshTo)
                    : Json("""{"access_token":"new","refresh_token":"refresh-2","expires_in":900}""");
            }

            if (RedirectApiTo is not null)
                return Redirect(RedirectApiTo);

            return AlwaysUnauthorized || bearer == "old"
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : new HttpResponseMessage(HttpStatusCode.OK);
        }

        private static HttpResponseMessage Redirect(string location)
        {
            var response = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
            response.Headers.Location = new Uri(location);
            return response;
        }

        private static HttpResponseMessage Json(string json) =>
            new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    // Reports no length and cannot seek, like a body streamed from a pipe or a socket.
    private sealed class NonSeekableStream(string text) : Stream
    {
        private readonly MemoryStream _inner = new(Encoding.UTF8.GetBytes(text));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
