using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Azure.Identity;
using Xunit;

namespace Quotes.Bff.Tests;

public sealed class BffTests : IDisposable
{
    private readonly BffFactory _factory = new();
    private HttpClient? _client;
    private HttpClient Client => _client ??= _factory.CreateClient();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _client?.Dispose();
        _factory.Dispose();
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static HttpRequestMessage UserPost(string path, string json)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = Json(json) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "user-token");
        return request;
    }

    [Fact]
    public async Task Health_Returns200()
    {
        using var r = await Client.GetAsync("/health", Ct);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
    }

    [Fact]
    public async Task List_CallsServicePathWithManagedIdentityToken_AndNeverExposesIt()
    {
        _factory.Upstream.Respond = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("[{\"id\":1,\"author\":\"A\",\"text\":\"T\"}]", Encoding.UTF8, "application/json")
        };

        using var r = await Client.GetAsync("/api/quotes?page=2&size=5", Ct);

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("\"author\":\"A\"", await r.Content.ReadAsStringAsync(Ct));
        var seen = Assert.Single(_factory.Upstream.Requests);
        Assert.Equal("/api/service/quotes?page=2&size=5", seen.PathAndQuery);
        Assert.Equal("Bearer " + FakeUpstream.ManagedIdentityToken, seen.Authorization);
        Assert.DoesNotContain(r.Headers, h => h.Value.Any(v => v.Contains(FakeUpstream.ManagedIdentityToken)));
    }

    [Fact]
    public async Task List_BrowserAuthorizationHeader_IsNotForwardedOnReads()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "user-token");
        using var r = await Client.SendAsync(request, Ct);

        Assert.Equal("Bearer " + FakeUpstream.ManagedIdentityToken, _factory.Upstream.Requests.Single().Authorization);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("size=0")]
    [InlineData("size=101")]
    [InlineData("page=-1&size=10")]
    public async Task List_InvalidPagination_Returns400_WithoutCallingUpstream(string query)
    {
        using var r = await Client.GetAsync("/api/quotes?" + query, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Empty(_factory.Upstream.Requests);
        Assert.Equal(0, _factory.Credential.Calls);
    }

    [Fact]
    public async Task Details_ForwardsToServiceDetailPath()
    {
        using var r = await Client.GetAsync("/api/quotes/7", Ct);

        Assert.Equal("/api/service/quotes/7", _factory.Upstream.Requests.Single().PathAndQuery);
    }

    [Fact]
    public async Task Details_NonIntegerId_Returns404_WithoutCallingUpstream()
    {
        using var r = await Client.GetAsync("/api/quotes/abc", Ct);

        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Empty(_factory.Upstream.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task Details_UpstreamClientError_KeepsStatus(HttpStatusCode status)
    {
        _factory.Upstream.Respond = _ => new HttpResponseMessage(status);
        using var r = await Client.GetAsync("/api/quotes/1", Ct);
        Assert.Equal(status, r.StatusCode);
    }

    [Fact]
    public async Task List_UpstreamServerError_Returns502()
    {
        _factory.Upstream.Respond = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        using var r = await Client.GetAsync("/api/quotes", Ct);
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
    }

    [Fact]
    public async Task List_UpstreamUnreachable_Returns502()
    {
        _factory.Upstream.Respond = _ => throw new HttpRequestException("down");
        using var r = await Client.GetAsync("/api/quotes", Ct);
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
    }

    [Fact]
    public async Task List_UpstreamTimeout_Returns504()
    {
        _factory.Upstream.Respond = _ => throw new TaskCanceledException("timeout");
        using var r = await Client.GetAsync("/api/quotes", Ct);
        Assert.Equal(HttpStatusCode.GatewayTimeout, r.StatusCode);
    }

    [Fact]
    public async Task List_ManagedIdentityUnavailable_Returns503_AndNeverFallsBackToAnonymous()
    {
        _factory.Credential.Failure = new CredentialUnavailableException("no identity");
        using var r = await Client.GetAsync("/api/quotes", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Empty(_factory.Upstream.Requests);
    }

    [Fact]
    public async Task Login_ForwardsBodyWithoutManagedIdentityToken()
    {
        using var r = await Client.PostAsync("/api/auth/login", Json("{\"email\":\"a@b.c\",\"password\":\"x\"}"), Ct);

        var seen = Assert.Single(_factory.Upstream.Requests);
        Assert.Equal("/api/auth/login", seen.PathAndQuery);
        Assert.Null(seen.Authorization);
        Assert.Contains("a@b.c", seen.Body);
        Assert.Equal(0, _factory.Credential.Calls);
    }

    [Fact]
    public async Task Login_UpstreamRejects_KeepsStatus()
    {
        _factory.Upstream.Respond = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);
        using var r = await Client.PostAsync("/api/auth/login", Json("{}"), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    [Fact]
    public async Task CreateQuote_WithoutUserToken_Returns401_AndNeverUsesManagedIdentity()
    {
        using var r = await Client.PostAsync("/api/quotes", Json("{\"author\":\"a\",\"text\":\"t\"}"), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Empty(_factory.Upstream.Requests);
        Assert.Equal(0, _factory.Credential.Calls);
    }

    [Fact]
    public async Task CreateQuote_ForwardsTheUsersOwnToken_NotTheManagedIdentity()
    {
        using var request = UserPost("/api/quotes", "{\"author\":\"a\",\"text\":\"t\"}");
        _factory.Upstream.Respond = _ => new HttpResponseMessage(HttpStatusCode.Created) { Content = Json("{\"id\":3}") };

        using var r = await Client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var seen = Assert.Single(_factory.Upstream.Requests);
        Assert.Equal("/api/quotes", seen.PathAndQuery);
        Assert.Equal("Bearer user-token", seen.Authorization);
        Assert.Equal(0, _factory.Credential.Calls);
    }

    [Fact]
    public async Task CreateQuote_NonJsonBody_Returns415()
    {
        using var request = UserPost("/api/quotes", "x");
        request.Content = new StringContent("x", Encoding.UTF8, "text/plain");
        using var r = await Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, r.StatusCode);
    }

    [Theory]
    [InlineData("DELETE", "/api/quotes/1")]
    [InlineData("PUT", "/api/quotes/1")]
    [InlineData("POST", "/api/service/quotes")]
    [InlineData("GET", "/api/service/quotes")]
    public async Task UnsupportedRoutes_AreNotForwarded(string method, string path)
    {
        using var r = await Client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), Ct);

        Assert.True(r.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
        Assert.Empty(_factory.Upstream.Requests);
    }

    [Fact]
    public async Task Cors_AllowedOrigin_IsEchoedExactly()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes");
        request.Headers.Add("Origin", BffFactory.AllowedOrigin);
        using var r = await Client.SendAsync(request, Ct);

        Assert.Equal(BffFactory.AllowedOrigin, r.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("https://wonderful-meadow-0419ae200.4.azurestaticapps.net.evil.example")]
    [InlineData("http://wonderful-meadow-0419ae200.4.azurestaticapps.net")]
    public async Task Cors_UnknownOrigin_GetsNoAllowOriginHeader(string origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes");
        request.Headers.Add("Origin", origin);
        using var r = await Client.SendAsync(request, Ct);

        Assert.False(r.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Cors_Preflight_AllowsAuthorizationHeaderForApprovedOriginOnly()
    {
        using var ok = new HttpRequestMessage(HttpMethod.Options, "/api/quotes");
        ok.Headers.Add("Origin", BffFactory.AllowedOrigin);
        ok.Headers.Add("Access-Control-Request-Method", "POST");
        ok.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");
        using var allowed = await Client.SendAsync(ok, Ct);
        Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
        Assert.Equal(BffFactory.AllowedOrigin, allowed.Headers.GetValues("Access-Control-Allow-Origin").Single());

        using var bad = new HttpRequestMessage(HttpMethod.Options, "/api/quotes");
        bad.Headers.Add("Origin", "https://evil.example");
        bad.Headers.Add("Access-Control-Request-Method", "POST");
        using var denied = await Client.SendAsync(bad, Ct);
        Assert.False(denied.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData("Cors:AllowedOrigins:0", "*")]
    [InlineData("Cors:AllowedOrigins:0", "https://host.example/")]
    [InlineData("QuotesApi:BaseUrl", "http://not-loopback.example/")]
    [InlineData("QuotesApi:Scope", "api://x")]
    public void InvalidConfiguration_StopsStartup(string key, string value)
    {
        using var factory = new BffFactory().WithWebHostBuilder(b => b.UseSetting(key, value));
        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }
}
