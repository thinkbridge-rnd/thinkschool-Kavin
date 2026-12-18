using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Integration;

public sealed class AuthApiTests : IAsyncDisposable
{
    private readonly QuotesApiFactory _factory = new();
    private HttpClient? _client;

    // An anonymous client: it sends no token unless a test adds one to a request.
    private HttpClient Client => _client ??= _factory.CreateClient();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Login ----

    [Fact]
    public async Task Login_WithValidCredentials_ReturnsOnlyTheThreeFieldsAndAnHs256Token()
    {
        await _factory.EnsureTestUserAsync(Ct);

        // The email is matched after trimming and lowercasing.
        using var response = await LoginAsync("  TESTER@Example.test ", _factory.TestUserPassword);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(["access_token", "refresh_token", "expires_in"],
            json.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.Equal(900, json.RootElement.GetProperty("expires_in").GetInt32());

        var token = new JsonWebToken(json.RootElement.GetProperty("access_token").GetString());
        Assert.Equal("HS256", token.Alg);
        Assert.Equal(QuotesApiFactory.Issuer, token.Issuer);
        Assert.Equal([QuotesApiFactory.Audience], token.Audiences);
        Assert.Equal((await GetTestUserAsync()).Id.ToString(), token.Subject);
        Assert.Equal(_factory.Clock.UtcNow.UtcDateTime, token.IssuedAt);
        Assert.Equal(token.IssuedAt, token.ValidFrom);
        Assert.Equal(TimeSpan.FromMinutes(15), token.ValidTo - token.IssuedAt);
    }

    [Fact]
    public async Task Login_WrongPasswordAndUnknownEmail_ReturnTheSameResponse()
    {
        await _factory.EnsureTestUserAsync(Ct);

        using var wrongPassword = await LoginAsync(QuotesApiFactory.TestUserEmail, "not-the-password");
        using var unknownEmail = await LoginAsync("nobody@example.test", _factory.TestUserPassword);

        foreach (var response in new[] { wrongPassword, unknownEmail })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }

        // traceId is different for every request, so it is left out of the comparison.
        var first = await ReadBodyWithoutTraceIdAsync(wrongPassword);
        Assert.Equal(first, await ReadBodyWithoutTraceIdAsync(unknownEmail));
        Assert.Equal("Invalid email or password.", JsonNode.Parse(first)!["detail"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null, "password", "email")]
    [InlineData("  ", "password", "email")]
    [InlineData("tester@example.test", null, "password")]
    [InlineData("tester@example.test", "", "password")]
    public async Task Login_MissingEmailOrPassword_Returns400(string? email, string? password, string field)
    {
        using var response = await LoginAsync(email, password);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = Assert.IsType<HttpValidationProblemDetails>(
            await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(Ct));
        Assert.Equal([field], problem.Errors.Keys);
    }

    [Fact]
    public async Task Login_PasswordLimitIsCountedInUtf8BytesNotCharacters()
    {
        await _factory.EnsureTestUserAsync(Ct);

        // "€" is 3 bytes in UTF-8. 24 of them are exactly 72 bytes: allowed, just wrong.
        using var atLimit = await LoginAsync(QuotesApiFactory.TestUserEmail, new string('€', 24));
        Assert.Equal(HttpStatusCode.Unauthorized, atLimit.StatusCode);

        // 25 characters but 75 bytes: rejected before BCrypt could silently truncate it.
        using var overLimit = await LoginAsync(QuotesApiFactory.TestUserEmail, new string('€', 25));
        Assert.Equal(HttpStatusCode.BadRequest, overLimit.StatusCode);
        var problem = Assert.IsType<HttpValidationProblemDetails>(
            await overLimit.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(Ct));
        Assert.Equal(["Password must be 72 UTF-8 bytes or fewer."], problem.Errors["password"]);
    }

    // ---- Public and protected endpoints ----

    [Fact]
    public async Task CreateQuote_WithoutToken_Returns401WithBearerChallengeAndSavesNothing()
    {
        using var response = await Client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Hello"), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var challenge = Assert.Single(response.Headers.WwwAuthenticate);
        Assert.Equal("Bearer", challenge.Scheme);
        Assert.Null(challenge.Parameter); // no token was sent, so there is no error to report
        await AssertNoQuotesSavedAsync();
    }

    [Fact]
    public async Task DeleteQuote_WithoutToken_Returns401AndKeepsTheQuote()
    {
        var quote = await CreateQuoteAsAuthenticatedUserAsync();

        using var response = await Client.DeleteAsync($"/api/quotes/{quote.Id}", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        using var get = await Client.GetAsync($"/api/quotes/{quote.Id}", Ct);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
    }

    [Fact]
    public async Task GetEndpoints_WithoutToken_StayPublic()
    {
        var quote = await CreateQuoteAsAuthenticatedUserAsync();

        using var list = await Client.GetAsync("/api/quotes", Ct);
        using var single = await Client.GetAsync($"/api/quotes/{quote.Id}", Ct);

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(HttpStatusCode.OK, single.StatusCode);
    }

    // ---- Token lifetime ----

    [Fact]
    public async Task AccessToken_IsAcceptedForFifteenMinutesThenRejectedAsExpired()
    {
        var login = await _factory.LoginAsync(Client, Ct);

        _factory.Clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));
        using var beforeExpiry = await PostQuoteWithTokenAsync(login.AccessToken);
        Assert.Equal(HttpStatusCode.Created, beforeExpiry.StatusCode);

        _factory.Clock.Advance(TimeSpan.FromSeconds(2)); // 1 second after expiry; ClockSkew is zero
        using var afterExpiry = await PostQuoteWithTokenAsync(login.AccessToken);
        AssertInvalidToken(afterExpiry, "The token expired at");
    }

    [Fact]
    public async Task AccessToken_AtExactExpiry_IsRejected()
    {
        var login = await _factory.LoginAsync(Client, Ct);
        var token = new JsonWebToken(login.AccessToken);
        _factory.Clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(token.ValidTo, _factory.Clock.UtcNow.UtcDateTime);

        using var response = await PostQuoteWithTokenAsync(login.AccessToken);

        AssertInvalidToken(response, "The token expired at");
        await AssertNoQuotesSavedAsync();
    }

    [Fact]
    public async Task Token_WithFutureNotBefore_IsRejected()
    {
        using var response = await PostQuoteWithTokenAsync(
            TestJwt.Create(_factory, notBeforeOffset: TimeSpan.FromMinutes(1)));

        AssertInvalidToken(response, "The token is not valid before");
        await AssertNoQuotesSavedAsync();
    }

    [Fact]
    public async Task Token_WithoutExpiry_IsRejected()
    {
        using var response = await PostQuoteWithTokenAsync(TestJwt.Create(_factory, includeExpiry: false));

        AssertInvalidToken(response, "The token has no expiration");
        await AssertNoQuotesSavedAsync();
    }

    [Fact]
    public async Task Token_ThatExpiresBeforeItBecomesValid_IsRejected()
    {
        var payload = TestJwt.ValidPayload(_factory);
        var now = _factory.Clock.UtcNow.ToUnixTimeSeconds();
        payload["nbf"] = now + 600;
        payload["exp"] = now + 300;

        using var response = await PostQuoteWithTokenAsync(TestJwt.CreateRaw(payload, _factory.SigningKey));

        AssertInvalidToken(response, "The token lifetime is invalid");
        await AssertNoQuotesSavedAsync();
    }

    // ---- Signature, algorithm, issuer and audience ----

    [Fact]
    public async Task Token_SignedWithAnotherKey_IsRejected()
    {
        var otherKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

        using var response = await PostQuoteWithTokenAsync(TestJwt.Create(_factory, key: otherKey));

        AssertInvalidToken(response, "The signature key was not found");
        await AssertNoQuotesSavedAsync();
    }

    [Theory]
    [InlineData("someone-else", QuotesApiFactory.Audience, "The issuer 'someone-else' is invalid")]
    [InlineData(QuotesApiFactory.Issuer, "someone-else", "The audience")]
    public async Task Token_WithWrongIssuerOrAudience_IsRejected(string issuer, string audience, string description)
    {
        using var response = await PostQuoteWithTokenAsync(TestJwt.Create(_factory, issuer: issuer, audience: audience));

        AssertInvalidToken(response, description);
        await AssertNoQuotesSavedAsync();
    }

    [Fact]
    public async Task UnsignedToken_IsRejected()
    {
        var unsigned = TestJwt.CreateRaw(TestJwt.ValidPayload(_factory), hs256Key: null);
        Assert.EndsWith(".", unsigned); // "alg":"none" with an empty signature

        using var response = await PostQuoteWithTokenAsync(unsigned);

        AssertInvalidToken(response);
        await AssertNoQuotesSavedAsync();
    }

    [Theory]
    [InlineData("not-a-jwt")]
    [InlineData("a.b.c")]
    public async Task MalformedToken_IsRejected(string token)
    {
        using var response = await PostQuoteWithTokenAsync(token);

        AssertInvalidToken(response);
        await AssertNoQuotesSavedAsync();
    }

    [Fact]
    public async Task Hs512Token_SignedWithTheCorrectKey_IsRejectedBecauseOnlyHs256IsAllowed()
    {
        // A 512-bit key is large enough for both HS256 and HS512, so the HS512
        // token below is genuinely valid. It can only fail because of its algorithm.
        await using var factory = new QuotesApiFactory(signingKeyBytes: 64);
        using var client = factory.CreateClient();
        var hs256 = TestJwt.Create(factory, algorithm: SecurityAlgorithms.HmacSha256);
        var hs512 = TestJwt.Create(factory, algorithm: SecurityAlgorithms.HmacSha512);

        Assert.Equal("HS512", new JsonWebToken(hs512).Alg);
        var check = await new JsonWebTokenHandler().ValidateTokenAsync(hs512, new TokenValidationParameters
        {
            ValidIssuer = QuotesApiFactory.Issuer,
            ValidAudience = QuotesApiFactory.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(factory.SigningKey),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha512],
            LifetimeValidator = (notBefore, expires, _, parameters) =>
                JwtLifetimeValidator.Validate(notBefore, expires, parameters, factory.Clock)
        });
        Assert.True(check.IsValid, check.Exception?.Message);

        using var accepted = await SendCreateQuoteAsync(client, hs256);
        using var rejected = await SendCreateQuoteAsync(client, hs512);

        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        AssertInvalidToken(rejected);
    }

    // ---- Refresh token placeholder ----

    [Fact]
    public async Task RefreshToken_IsRandom32BytesAndIsNotAcceptedAsAnAccessToken()
    {
        var first = await _factory.LoginAsync(Client, Ct);
        var second = await _factory.LoginAsync(Client, Ct);

        Assert.NotEqual(first.RefreshToken, second.RefreshToken);
        Assert.Equal(32, Base64Url.DecodeFromChars(first.RefreshToken).Length);

        using var response = await PostQuoteWithTokenAsync(first.RefreshToken);
        AssertInvalidToken(response);
        await AssertNoQuotesSavedAsync();
    }

    // ---- Startup validation of the signing key ----

    [Theory]
    [InlineData(null, "Jwt:SigningKey is missing")]
    [InlineData("", "Jwt:SigningKey is missing")]
    [InlineData("not base64!", "Jwt:SigningKey must be Base64-encoded")]
    public async Task Startup_FailsWhenSigningKeyIsMissingOrMalformed(string? signingKey, string expectedMessage)
    {
        await using var factory = QuotesApiFactory.WithSigningKeySetting(signingKey);

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(expectedMessage, AllMessages(exception));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(31)]
    public async Task Startup_FailsWhenSigningKeyIsShorterThan256Bits(int keyBytes)
    {
        await using var factory = new QuotesApiFactory(signingKeyBytes: keyBytes);

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("must decode to at least 32 bytes", AllMessages(exception));
    }

    [Theory]
    [InlineData("Jwt:AccessTokenMinutes", "0", "Jwt:AccessTokenMinutes must be between 1 and 60")]
    [InlineData("Jwt:AccessTokenMinutes", "61", "Jwt:AccessTokenMinutes must be between 1 and 60")]
    [InlineData("Jwt:RefreshTokenDays", "0", "Jwt:RefreshTokenDays must be between 1 and 90")]
    [InlineData("Jwt:RefreshTokenDays", "91", "Jwt:RefreshTokenDays must be between 1 and 90")]
    [InlineData("Jwt:Issuer", "", "Jwt:Issuer is required")]
    [InlineData("Jwt:Audience", " ", "Jwt:Audience is required")]
    public async Task Startup_FailsWhenARequiredJwtSettingIsMissingOrOutOfRange(
        string key, string value, string expectedMessage)
    {
        await using var factory = new QuotesApiFactory
        {
            SettingOverrides = new Dictionary<string, string?> { [key] = value }
        };

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(expectedMessage, AllMessages(exception));
    }

    // ---- Configuration reload ----

    // A reload of Jwt:SigningKey (for example a rotated Key Vault secret) must not split
    // the app: TokenService and JwtBearer both read IOptions<JwtOptions>, so they keep
    // signing and validating with the startup key until the app restarts.
    [Fact]
    public async Task SigningKeyReloadedAtRuntime_TokensAreStillIssuedAndValidatedWithTheStartupKey()
    {
        var before = await _factory.LoginAsync(Client, Ct);
        var reloadedKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var configuration = (Microsoft.Extensions.Configuration.IConfigurationRoot)
            _factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
        configuration["Jwt:SigningKey"] = Convert.ToBase64String(reloadedKey);
        configuration.Reload();

        var after = await _factory.LoginAsync(Client, Ct);
        using var beforeResponse = await PostQuoteWithTokenAsync(before.AccessToken);
        using var afterResponse = await PostQuoteWithTokenAsync(after.AccessToken);
        using var reloadedKeyResponse = await PostQuoteWithTokenAsync(TestJwt.Create(_factory, key: reloadedKey));

        Assert.Equal(HttpStatusCode.Created, beforeResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Created, afterResponse.StatusCode);
        AssertInvalidToken(reloadedKeyResponse);
    }

    // ---- Logging ----

    [Fact]
    public async Task Logs_NeverContainPasswordsHashesSigningKeyOrTokens()
    {
        await using var factory = new QuotesApiFactory { CaptureAllLogs = true };
        using var client = factory.CreateClient();
        const string wrongPassword = "wrong-password-7Qx";

        var login = await factory.LoginAsync(client, Ct);
        (await LoginWithAsync(client, QuotesApiFactory.TestUserEmail, wrongPassword)).Dispose();
        (await LoginWithAsync(client, "nobody@example.test", wrongPassword)).Dispose();
        var badToken = TestJwt.Create(factory, key: System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        (await SendCreateQuoteAsync(client, login.AccessToken)).Dispose();
        (await SendCreateQuoteAsync(client, badToken)).Dispose();
        (await SendCreateQuoteAsync(client, login.RefreshToken)).Dispose();
        factory.Clock.Advance(TimeSpan.FromMinutes(16));
        (await SendCreateQuoteAsync(client, login.AccessToken)).Dispose();

        string passwordHash;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
            passwordHash = (await db.Users.SingleAsync(Ct)).PasswordHash;
        }

        var entries = factory.Logs.Entries;
        // Proves the capture includes the authentication handler's own logs.
        Assert.Contains(entries, entry => entry.Category.Contains("JwtBearer"));

        string[] secrets =
        [
            factory.TestUserPassword, wrongPassword, passwordHash, Convert.ToBase64String(factory.SigningKey),
            login.AccessToken, login.AccessToken.Split('.')[2], login.RefreshToken,
            TokenService.HashRefreshToken(login.RefreshToken), badToken, badToken.Split('.')[2]
        ];
        foreach (var (category, text) in entries)
        foreach (var secret in secrets)
            Assert.False(text.Contains(secret, StringComparison.Ordinal), $"A secret was logged by {category}.");
    }

    // ---- Helpers ----

    private Task<HttpResponseMessage> LoginAsync(string? email, string? password) =>
        LoginWithAsync(Client, email, password);

    private static Task<HttpResponseMessage> LoginWithAsync(HttpClient client, string? email, string? password) =>
        client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password), Ct);

    private Task<HttpResponseMessage> PostQuoteWithTokenAsync(string token) => SendCreateQuoteAsync(Client, token);

    private static Task<HttpResponseMessage> SendCreateQuoteAsync(HttpClient client, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new CreateQuoteRequest("Ada", "A protected quote."))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request, Ct);
    }

    private async Task<QuoteResponse> CreateQuoteAsAuthenticatedUserAsync()
    {
        var login = await _factory.LoginAsync(Client, Ct);
        using var response = await PostQuoteWithTokenAsync(login.AccessToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Assert.IsType<QuoteResponse>(await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct));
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

    private async Task AssertNoQuotesSavedAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        Assert.Equal(0, await db.Quotes.IgnoreQueryFilters().CountAsync(Ct));
    }

    private async Task<User> GetTestUserAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        return await db.Users.SingleAsync(Ct);
    }

    private static async Task<string> ReadBodyWithoutTraceIdAsync(HttpResponseMessage response)
    {
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
        body.Remove("traceId");
        return body.ToJsonString();
    }

    // Also used by StartupValidationOrderTests.
    internal static string AllMessages(Exception exception)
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
