using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Xunit;

namespace Quotes.Tests.Integration;

// /api/service/quotes: app-only Entra tokens holding the Quotes.Read application role.
// Tokens are built in memory (see EntraAuthTests); no test contacts Azure.
public sealed class ServiceReadAuthorizationTests : IAsyncDisposable
{
    private readonly QuotesApiFactory _factory = new();
    private HttpClient? _client;
    private HttpClient Client => _client ??= _factory.CreateClient();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<HttpResponseMessage> GetAsync(string url, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await Client.SendAsync(request, Ct);
    }

    private string ReaderToken() => TestJwt.CreateEntra(_factory, scopes: null, roles: ["Quotes.Read"]);

    [Fact]
    public async Task ServiceList_WithoutToken_Returns401()
    {
        using var response = await GetAsync("/api/service/quotes", null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ServiceList_WithGarbageToken_Returns401()
    {
        using var response = await GetAsync("/api/service/quotes", "not-a-jwt");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ServiceList_WithReadRole_Returns200()
    {
        using var response = await GetAsync("/api/service/quotes?page=1&size=20", ReaderToken());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(await response.Content.ReadFromJsonAsync<List<object>>(Ct) ?? []);
    }

    [Fact]
    public async Task ServiceList_WithInvalidPagination_Returns400()
    {
        using var response = await GetAsync("/api/service/quotes?size=101", ReaderToken());
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ServiceGetById_WithReadRole_MissingQuote_Returns404()
    {
        using var response = await GetAsync("/api/service/quotes/9999", ReaderToken());
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("Quotes.Write")]   // the write role alone is not the read role
    [InlineData("quotes.read")]    // roles are case-sensitive
    [InlineData("Other.Role")]
    public async Task ServiceList_WithoutReadRole_Returns403(string role)
    {
        using var response = await GetAsync("/api/service/quotes", TestJwt.CreateEntra(_factory, scopes: null, roles: [role]));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ServiceList_DelegatedUserToken_EvenWithReadRoleClaim_Returns403()
    {
        // A user token (scp present) is judged by scopes only: app roles never count.
        var token = TestJwt.CreateEntra(_factory, scopes: "Quotes.Write", roles: ["Quotes.Read"]);
        using var response = await GetAsync("/api/service/quotes", token);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ServiceList_InternalJwt_Returns403()
    {
        using var response = await GetAsync("/api/service/quotes", TestJwt.Create(_factory));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ServiceList_FromClientNotInAllowList_Returns401()
    {
        var token = TestJwt.CreateEntra(_factory, scopes: null, roles: ["Quotes.Read"],
            clientAppId: "99999999-9999-9999-9999-999999999999");
        using var response = await GetAsync("/api/service/quotes", token);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ServiceList_WrongAudience_Returns401()
    {
        var token = TestJwt.CreateEntra(_factory, scopes: null, roles: ["Quotes.Read"],
            audience: "99999999-9999-9999-9999-999999999999");
        using var response = await GetAsync("/api/service/quotes", token);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ServiceList_WrongTenant_Returns401()
    {
        var token = TestJwt.CreateEntra(_factory, scopes: null, roles: ["Quotes.Read"],
            tenantId: "99999999-9999-9999-9999-999999999999");
        using var response = await GetAsync("/api/service/quotes", token);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task CreateQuote_WithReadOnlyAppToken_Returns403_AndWritesNothing()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new { author = "Reader", text = "Must not be written" })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ReaderToken());

        using var response = await Client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var list = await GetAsync("/api/quotes", null);
        Assert.Empty(await list.Content.ReadFromJsonAsync<List<object>>(Ct) ?? []);
    }

    [Fact]
    public async Task ServiceList_Accepted_LogsValidatedClaimsButNeverTheToken()
    {
        var token = ReaderToken();
        using var response = await GetAsync("/api/service/quotes", token);

        var entry = Assert.Single(_factory.Logs.Entries, e => e.Category == "QuotesApi.ServiceCaller").Text;
        Assert.Contains($"azp={QuotesApiFactory.EntraClientAppId}", entry);
        Assert.Contains($"tid={QuotesApiFactory.EntraTenantId}", entry);
        Assert.Contains($"aud={QuotesApiFactory.EntraClientId}", entry);
        Assert.Contains("roles=Quotes.Read", entry);
        Assert.Contains("scheme=EntraId", entry);
        Assert.DoesNotContain(token, entry);
    }

    [Fact]
    public async Task PublicQuoteList_StaysAnonymous()
    {
        using var response = await GetAsync("/api/quotes", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
