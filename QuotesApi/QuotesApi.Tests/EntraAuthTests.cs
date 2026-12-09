using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Models;
using Xunit;

namespace QuotesApi.Tests;

// Entra ID access tokens, accepted next to the internal JWT. Every token here is
// built in memory and signed with the factory's RSA key, which the Entra handler
// trusts in place of Entra's published keys. No test contacts Azure.
public sealed class EntraAuthTests : IAsyncDisposable
{
    private const string ClientId = QuotesApiFactory.EntraClientId;
    private const string TenantId = QuotesApiFactory.EntraTenantId;

    private readonly QuotesApiFactory _factory = new();
    private HttpClient? _client;

    private HttpClient Client => _client ??= _factory.CreateClient();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Test setup itself ----

    [Fact]
    public void EntraHandler_UsesInMemoryMetadata_SoTestsNeverCallAzure()
    {
        var options = _factory.Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(AuthenticationExtensions.EntraIdScheme);

        Assert.IsType<StaticConfigurationManager<OpenIdConnectConfiguration>>(options.ConfigurationManager);
        // The production settings are still the real v2 authority for the tenant.
        Assert.Equal($"https://login.microsoftonline.com/{TenantId}/v2.0", options.Authority);
        Assert.Equal(QuotesApiFactory.EntraIssuer, options.TokenValidationParameters.ValidIssuer);
        Assert.Equal(ClientId, options.TokenValidationParameters.ValidAudience);
        Assert.Equal([SecurityAlgorithms.RsaSha256], options.TokenValidationParameters.ValidAlgorithms);
    }

    // ---- Delegated tokens (a user signed in): "scp" ----

    [Theory]
    [InlineData("Quotes.Write")]
    [InlineData("openid profile User.Read Quotes.Write")]
    [InlineData("  Quotes.Write   User.Read ")]
    public async Task DelegatedToken_WithQuotesWriteScope_CanCreateQuote(string scopes)
    {
        using var response = await PostQuoteAsync(TestJwt.CreateEntra(_factory, scopes: scopes));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, await CountQuotesAsync());
    }

    [Theory]
    [InlineData("Quotes.Read")]
    [InlineData("quotes.write")]        // scopes are case-sensitive
    [InlineData("Quotes.Write.All")]    // a longer name is a different scope
    [InlineData("Quotes")]
    [InlineData("Quotes.Write,User.Read")] // only spaces separate scopes
    [InlineData("")]
    public async Task DelegatedToken_WithoutQuotesWriteScope_IsForbidden(string scopes)
    {
        using var response = await PostQuoteAsync(TestJwt.CreateEntra(_factory, scopes: scopes));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await CountQuotesAsync());
    }

    [Fact]
    public async Task DelegatedToken_WithAppRoleButWithoutScope_IsForbidden()
    {
        // A user can be assigned an app role, but a delegated token is judged only
        // by its scopes: the role does not stand in for the consented permission.
        var token = TestJwt.CreateEntra(_factory, scopes: "User.Read", roles: ["Quotes.Write"]);

        using var response = await PostQuoteAsync(token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await CountQuotesAsync());
    }

    // ---- Application tokens (no user): "roles", no "scp" ----

    [Theory]
    [InlineData("Quotes.Write")]
    [InlineData("Quotes.Read,Quotes.Write")]
    public async Task AppToken_WithQuotesWriteRole_CanCreateQuote(string roles)
    {
        using var response = await PostQuoteAsync(TestJwt.CreateEntra(_factory, scopes: null, roles: SplitRoles(roles)));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Theory]
    [InlineData("Quotes.Read")]
    [InlineData("quotes.write")]
    [InlineData("")] // an empty "roles" array
    public async Task AppToken_WithoutQuotesWriteRole_IsForbidden(string roles)
    {
        using var response = await PostQuoteAsync(TestJwt.CreateEntra(_factory, scopes: null, roles: SplitRoles(roles)));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await CountQuotesAsync());
    }

    [Fact]
    public async Task Token_WithNeitherScopesNorRoles_IsForbidden()
    {
        using var response = await PostQuoteAsync(TestJwt.CreateEntra(_factory, scopes: null, roles: null));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ---- DELETE uses the same policy; GET stays public ----

    [Fact]
    public async Task Delete_RequiresQuotesWritePermissionToo()
    {
        var quote = await CreateQuoteWithInternalTokenAsync();

        using var forbidden = await SendAsync(HttpMethod.Delete, $"/api/quotes/{quote.Id}",
            TestJwt.CreateEntra(_factory, scopes: "Quotes.Read"));
        using var deleted = await SendAsync(HttpMethod.Delete, $"/api/quotes/{quote.Id}",
            TestJwt.CreateEntra(_factory));

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Fact]
    public async Task Get_IsStillPublic_WithOrWithoutAnEntraToken()
    {
        using var anonymous = await Client.GetAsync("/api/quotes", Ct);
        using var withoutPermission = await SendAsync(HttpMethod.Get, "/api/quotes",
            TestJwt.CreateEntra(_factory, scopes: "User.Read"));

        Assert.Equal(HttpStatusCode.OK, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.OK, withoutPermission.StatusCode);
    }

    // ---- Internal JWT keeps working next to Entra ----

    [Fact]
    public async Task InternalToken_StillCreatesAndDeletesQuotes_WhenEntraIsEnabled()
    {
        var login = await _factory.LoginAsync(Client, Ct);

        using var created = await PostQuoteAsync(login.AccessToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var quote = (await created.Content.ReadFromJsonAsync<QuoteResponse>(Ct))!;

        using var deleted = await SendAsync(HttpMethod.Delete, $"/api/quotes/{quote.Id}", login.AccessToken);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Fact]
    public async Task NoToken_IsStill401WithBearerChallenge()
    {
        using var response = await Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "No token."), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
    }

    // ---- Audience: exactly the API's client ID ----

    [Theory]
    [InlineData("api://" + ClientId)]            // v2 tokens carry the GUID, not the URI
    [InlineData(ClientId + "/")]                 // no trailing-slash leniency
    [InlineData("9A8B7C6D-5E4F-4A3B-9C2D-1E0F99887766")] // exact string, not "same GUID"
    [InlineData("00000003-0000-0000-c000-000000000000")] // Microsoft Graph
    [InlineData(QuotesApiFactory.Audience)]      // the internal token's audience
    public async Task EntraToken_ForAnotherAudience_IsRejectedByTheEntraHandler(string audience)
    {
        using var response = await PostQuoteAsync(TestJwt.CreateEntra(_factory, audience: audience));

        AssertInvalidToken(response, "The audience");
        Assert.Equal(0, await CountQuotesAsync());
    }

    // ---- Issuer: only this tenant's v2 issuer reaches the Entra handler ----

    [Theory]
    [InlineData("https://login.microsoftonline.com/5f5f5f5f-1111-4222-8333-944444444444/v2.0")] // other tenant
    [InlineData("https://sts.windows.net/" + TenantId + "/")]                 // v1 token issuer
    [InlineData("https://login.microsoftonline.com/" + TenantId + "/v2.0/")]  // trailing slash
    [InlineData("https://LOGIN.microsoftonline.com/" + TenantId + "/v2.0")]   // case differs
    [InlineData("https://login.microsoftonline.com/common/v2.0")]
    public async Task EntraLikeToken_FromAnotherIssuer_IsRejected(string issuer)
    {
        // Not routed to Entra, so the internal handler rejects the unknown issuer.
        using var response = await PostQuoteAsync(TestJwt.CreateEntra(_factory, issuer: issuer));

        AssertInvalidToken(response, $"The issuer '{issuer}' is invalid");
        Assert.Equal(0, await CountQuotesAsync());
    }

    [Theory]
    [InlineData("5f5f5f5f-1111-4222-8333-944444444444")]
    [InlineData(null)]
    public async Task EntraToken_WhoseTenantClaimDoesNotMatch_IsRejected(string? tenantId)
    {
        using var response = await PostQuoteAsync(TestJwt.CreateEntra(_factory, tenantId: tenantId));

        AssertInvalidToken(response);
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData(null)]
    public async Task EntraToken_ThatIsNotVersion2_IsRejected(string? version)
    {
        using var response = await PostQuoteAsync(TestJwt.CreateEntra(_factory, version: version));

        AssertInvalidToken(response);
    }

    // ---- Signature and algorithm ----

    [Fact]
    public async Task EntraToken_SignedWithAnUnknownKey_IsRejected()
    {
        using var rsa = RSA.Create(2048);
        var attackerKey = new RsaSecurityKey(rsa) { KeyId = "attacker-key" };

        using var response = await PostQuoteAsync(TestJwt.CreateEntra(_factory, key: attackerKey));

        AssertInvalidToken(response, "The signature key was not found");
    }

    [Fact]
    public async Task EntraToken_SignedWithAnotherKeyUnderTheTrustedKeyId_IsRejected()
    {
        using var rsa = RSA.Create(2048);
        var impostor = new RsaSecurityKey(rsa) { KeyId = QuotesApiFactory.EntraKeyId };

        using var response = await PostQuoteAsync(TestJwt.CreateEntra(_factory, key: impostor));

        AssertInvalidToken(response);
    }

    [Fact]
    public async Task EntraIssuerToken_SignedWithTheInternalHs256Key_IsRejected()
    {
        // Algorithm confusion: a token that claims Entra as its issuer but is signed
        // with the internal HMAC key. It is routed to the Entra handler, which
        // only accepts RS256 with Entra's keys.
        var token = TestJwt.CreateEntra(_factory,
            key: new SymmetricSecurityKey(_factory.SigningKey), algorithm: SecurityAlgorithms.HmacSha256);

        using var response = await PostQuoteAsync(token);

        AssertInvalidToken(response);
        Assert.Equal(0, await CountQuotesAsync());
    }

    [Theory]
    [InlineData(SecurityAlgorithms.RsaSha512)]
    [InlineData(SecurityAlgorithms.RsaSsaPssSha256)]
    public async Task EntraToken_SignedWithTheTrustedKeyButAnotherAlgorithm_IsRejected(string algorithm)
    {
        using var response = await PostQuoteAsync(TestJwt.CreateEntra(_factory, algorithm: algorithm));

        AssertInvalidToken(response);
    }

    [Fact]
    public async Task UnsignedEntraToken_IsRejected()
    {
        var now = _factory.Clock.UtcNow.ToUnixTimeSeconds();
        var unsigned = TestJwt.CreateRaw(new Dictionary<string, object>
        {
            ["iss"] = QuotesApiFactory.EntraIssuer,
            ["aud"] = ClientId,
            ["tid"] = TenantId,
            ["ver"] = "2.0",
            ["scp"] = "Quotes.Write",
            ["iat"] = now,
            ["nbf"] = now,
            ["exp"] = now + 3600
        }, hs256Key: null);

        using var response = await PostQuoteAsync(unsigned);

        AssertInvalidToken(response);
    }

    // ---- Lifetime (checked with IClock, 120 s allowance for clock differences) ----

    [Fact]
    public async Task EntraToken_ExpiredWithinClockSkew_IsAccepted()
    {
        // Expired 60 s ago (exp = now + lifetime), inside the 120 s allowance.
        var token = TestJwt.CreateEntra(_factory,
            notBeforeOffset: TimeSpan.FromHours(-1), lifetime: TimeSpan.FromSeconds(-60));
        Assert.True(new JsonWebToken(token).ValidTo < _factory.Clock.UtcNow.UtcDateTime);

        using var response = await PostQuoteAsync(token);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task EntraToken_ExpiredBeyondClockSkew_IsRejected()
    {
        // Expired 121 s ago, just outside the 120 s allowance.
        var token = TestJwt.CreateEntra(_factory,
            notBeforeOffset: TimeSpan.FromHours(-1), lifetime: TimeSpan.FromSeconds(-121));

        using var response = await PostQuoteAsync(token);

        AssertInvalidToken(response, "The token expired");
    }

    [Fact]
    public async Task EntraToken_ExpiresWhenTheClockMovesPastItsExpiry()
    {
        var token = TestJwt.CreateEntra(_factory, lifetime: TimeSpan.FromMinutes(5));

        using var before = await PostQuoteAsync(token);
        _factory.Clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(120));
        using var after = await PostQuoteAsync(token);

        Assert.Equal(HttpStatusCode.Created, before.StatusCode);
        AssertInvalidToken(after, "The token expired");
    }

    [Fact]
    public async Task EntraToken_NotYetValidBeyondClockSkew_IsRejected()
    {
        using var response = await PostQuoteAsync(
            TestJwt.CreateEntra(_factory, notBeforeOffset: TimeSpan.FromSeconds(121)));

        AssertInvalidToken(response, "The token is not valid before");
    }

    [Fact]
    public async Task EntraToken_WithoutExpiry_IsRejected()
    {
        using var response = await PostQuoteAsync(TestJwt.CreateEntra(_factory, includeExpiry: false));

        AssertInvalidToken(response, "The token has no expiration");
    }

    // ---- Malformed input never causes a 500 ----

    public static TheoryData<string> MalformedAuthorizationHeaders()
    {
        static string B64(string text) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text));
        var rs256Header = B64("""{"alg":"RS256","typ":"JWT"}""");
        var entraPayload = B64($$"""{"iss":"{{QuotesApiFactory.EntraIssuer}}","aud":"{{ClientId}}"}""");

        return new TheoryData<string>
        {
            "Bearer not-a-jwt",
            "Bearer a.b.c",
            "Bearer ....",
            "Bearer ..",
            $"Bearer {rs256Header}.!!!not-base64!!!.sig",
            $"Bearer {rs256Header}.{B64("not json")}.sig",
            $"Bearer {rs256Header}.{B64("""{"iss":123}""")}.sig",
            $"Bearer {rs256Header}.{B64("""["iss"]""")}.sig",
            $"Bearer {rs256Header}.{B64("""{"iss":{"nested":true}}""")}.sig",
            $"Bearer {B64("not json")}.{entraPayload}.sig",
            // Entra issuer, readable claims, but the signature is garbage.
            $"Bearer {rs256Header}.{entraPayload}.!!!",
            $"Bearer {rs256Header}.{entraPayload}.",
            // Shaped like an encrypted token (JWE: five parts).
            $"Bearer {B64("""{"alg":"RSA-OAEP","enc":"A256GCM"}""")}.a.b.c.d",
            // Larger than the 250 KB limit the JWT library accepts.
            $"Bearer {rs256Header}.{new string('A', 300_000)}.sig",
            "Bearer ",
            "Basic dXNlcjpwYXNz"
        };
    }

    [Theory]
    [MemberData(nameof(MalformedAuthorizationHeaders))]
    public async Task MalformedAuthorizationHeader_Returns401_NeverAnError(string headerValue)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new CreateQuoteRequest("Ada", "Malformed token."))
        };
        Assert.True(request.Headers.TryAddWithoutValidation("Authorization", headerValue));

        using var response = await Client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await CountQuotesAsync());
    }

    // ---- EntraId:Enabled = false ----

    [Fact]
    public async Task WhenDisabled_StartsWithoutEntraSettings_AndInternalTokensStillWork()
    {
        await using var factory = new QuotesApiFactory
        {
            EntraEnabled = false,
            EntraSettingOverrides = new Dictionary<string, string?>
            {
                ["EntraId:TenantId"] = "",
                ["EntraId:ClientId"] = ""
            }
        };
        using var client = factory.CreateClient();
        var login = await factory.LoginAsync(client, Ct);

        using var response = await SendCreateQuoteAsync(client, login.AccessToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task WhenDisabled_AValidEntraToken_IsRejected()
    {
        await using var factory = new QuotesApiFactory { EntraEnabled = false };
        using var client = factory.CreateClient();

        using var response = await SendCreateQuoteAsync(client, TestJwt.CreateEntra(factory));

        // Never routed to Entra: the internal handler rejects the issuer.
        AssertInvalidToken(response, $"The issuer '{QuotesApiFactory.EntraIssuer}' is invalid");
    }

    // ---- Startup validation when enabled ----

    [Theory]
    [InlineData("EntraId:TenantId", "", "EntraId:TenantId must be a tenant ID")]
    [InlineData("EntraId:TenantId", "common", "EntraId:TenantId must be a tenant ID")]
    [InlineData("EntraId:TenantId", "organizations", "EntraId:TenantId must be a tenant ID")]
    [InlineData("EntraId:TenantId", "contoso.onmicrosoft.com", "EntraId:TenantId must be a tenant ID")]
    [InlineData("EntraId:ClientId", "", "EntraId:ClientId must be")]
    [InlineData("EntraId:ClientId", "api://quotes", "EntraId:ClientId must be")]
    [InlineData("EntraId:Instance", "http://login.microsoftonline.com/", "EntraId:Instance must be an absolute https URL")]
    [InlineData("EntraId:Instance", "not a url", "EntraId:Instance must be an absolute https URL")]
    [InlineData("EntraId:RequiredScope", "", "EntraId:RequiredScope is required")]
    [InlineData("EntraId:RequiredAppRole", " ", "EntraId:RequiredAppRole is required")]
    [InlineData("EntraId:ClockSkewSeconds", "600", "EntraId:ClockSkewSeconds must be between 0 and 300")]
    public async Task Startup_FailsWhenEnabledAndASettingIsMissingOrInvalid(string key, string value, string message)
    {
        await using var factory = new QuotesApiFactory
        {
            EntraSettingOverrides = new Dictionary<string, string?> { [key] = value }
        };

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(message, AllMessages(exception));
    }

    // ---- Helpers ----

    // "a,b" -> ["a", "b"]; "" -> [] (attributes cannot hold string arrays here).
    private static string[] SplitRoles(string roles) => roles.Split(',', StringSplitOptions.RemoveEmptyEntries);

    private Task<HttpResponseMessage> PostQuoteAsync(string token) => SendCreateQuoteAsync(Client, token);

    private static Task<HttpResponseMessage> SendCreateQuoteAsync(HttpClient client, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new CreateQuoteRequest("Ada", "A protected quote."))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request, Ct);
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return Client.SendAsync(request, Ct);
    }

    private async Task<QuoteResponse> CreateQuoteWithInternalTokenAsync()
    {
        var login = await _factory.LoginAsync(Client, Ct);
        using var response = await PostQuoteAsync(login.AccessToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct))!;
    }

    private async Task<int> CountQuotesAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        return await db.Quotes.IgnoreQueryFilters().CountAsync(Ct);
    }

    // RFC 6750: a rejected token gets 401 and WWW-Authenticate: Bearer error="invalid_token".
    private static void AssertInvalidToken(HttpResponseMessage response, string? descriptionContains = null)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var challenge = Assert.Single(response.Headers.WwwAuthenticate);
        Assert.Equal("Bearer", challenge.Scheme);
        Assert.Contains("error=\"invalid_token\"", challenge.Parameter);
        if (descriptionContains is not null)
            Assert.Contains(descriptionContains, challenge.Parameter);
    }

    private static string AllMessages(Exception exception)
    {
        var messages = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
            if (current is AggregateException aggregate)
                messages.AddRange(aggregate.InnerExceptions.Select(inner => inner.Message));
        }

        return string.Join(" | ", messages);
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        await _factory.DisposeAsync();
    }
}
