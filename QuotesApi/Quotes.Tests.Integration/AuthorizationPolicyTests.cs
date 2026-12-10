using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Repositories;
using Xunit;

namespace Quotes.Tests.Integration;

// Day 3 piece 2: the two named policies.
//   can-edit-quotes      claim-based: "permission" = "quotes.edit"           (POST, DELETE)
//   can-delete-own-quote custom requirement + handler, resource-based     (DELETE)
public sealed class AuthorizationPolicyTests : IAsyncDisposable
{
    private const string EntraUserA = "11111111-aaaa-4aaa-8aaa-000000000001";
    private const string EntraUserB = "11111111-bbbb-4bbb-8bbb-000000000002";
    private const string EntraAppA = "22222222-aaaa-4aaa-8aaa-000000000003";
    private const string EntraAppB = "22222222-bbbb-4bbb-8bbb-000000000004";

    private readonly QuotesApiFactory _factory = new();
    private HttpClient? _client;

    private HttpClient Client => _client ??= _factory.CreateClient();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // =====================================================================
    // Policy 1: can-edit-quotes (claim-based)
    // =====================================================================

    [Fact]
    public async Task CanEdit_NoToken_Returns401()
    {
        using var create = await PostQuoteAsync(token: null);
        using var delete = await DeleteQuoteAsync(1, token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, delete.StatusCode);
    }

    [Fact]
    public async Task CanEdit_InternalLoginToken_HasThePermissionClaim_AndCreates()
    {
        var token = await LoginAsync(QuotesApiFactory.TestUserEmail);

        Assert.Contains(new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(token).Claims,
            claim => claim.Type == "permission" && claim.Value == "quotes.edit");
        using var response = await PostQuoteAsync(token);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task CanEdit_InternalTokenWithoutThePermissionClaim_Returns403()
    {
        // A validly signed internal token without "permission" (what a token issued
        // before Day 3 piece 2 looks like). Authentication succeeds; the policy fails.
        var token = TestJwt.Create(_factory, includeEditPermission: false);

        using var response = await PostQuoteAsync(token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(response.Headers.WwwAuthenticate); // 403 is not a token problem
        Assert.Equal(0, await CountQuotesAsync(includeDeleted: true));
    }

    [Fact]
    public async Task CanEdit_InternalTokenWithAnotherPermissionValue_Returns403()
    {
        // The claim must have exactly the value quotes.edit.
        var withoutEdit = TestJwt.Create(_factory, includeEditPermission: false);
        var token = AddClaimToInternalToken(withoutEdit, "permission", "quotes.read");

        using var response = await PostQuoteAsync(token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("Quotes.Write", null, HttpStatusCode.Created)]                 // delegated
    [InlineData("openid Quotes.Write", null, HttpStatusCode.Created)]          // space-separated scp
    [InlineData(null, "Quotes.Write", HttpStatusCode.Created)]                 // app-only role
    [InlineData("Quotes.Read", null, HttpStatusCode.Forbidden)]
    [InlineData("User.Read", "Quotes.Write", HttpStatusCode.Forbidden)]        // delegated: roles ignored
    [InlineData(null, "Quotes.Read", HttpStatusCode.Forbidden)]
    public async Task CanEdit_EntraPermissionsAreNormalizedWithTheSameRulesAsBefore(
        string? scopes, string? role, HttpStatusCode expected)
    {
        var token = TestJwt.CreateEntra(_factory, scopes: scopes, roles: role is null ? null : [role]);

        using var response = await PostQuoteAsync(token);

        Assert.Equal(expected, response.StatusCode);
    }

    public static TheoryData<object> SmuggledPermissions() => new()
    {
        "quotes.edit",
        new[] { "quotes.edit", "admin" }
    };

    [Theory]
    [MemberData(nameof(SmuggledPermissions))]
    public async Task CanEdit_PermissionClaimSuppliedInsideAnEntraToken_IsIgnored(object smuggled)
    {
        // The token is genuine and its own scope is only Quotes.Read. A "permission"
        // claim inside it must not grant this API's permission: it is removed before
        // the trusted claim is derived from scp/roles.
        var token = TestJwt.CreateEntra(_factory, scopes: "Quotes.Read",
            extraClaims: new Dictionary<string, object> { ["permission"] = smuggled });

        using var response = await PostQuoteAsync(token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await CountQuotesAsync(includeDeleted: true));
    }

    [Fact]
    public async Task CanEdit_IsCheckedBeforeTheQuoteIsLookedUp_OnDelete()
    {
        // Without the permission, DELETE is 403 whether or not the quote exists.
        var noPermission = TestJwt.Create(_factory, includeEditPermission: false);

        using var missing = await DeleteQuoteAsync(999, noPermission);

        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
    }

    // =====================================================================
    // Policy 2: can-delete-own-quote (custom requirement, resource-based)
    // =====================================================================

    [Fact]
    public async Task Owner_InternalUser_CanDeleteOwnQuote()
    {
        var token = await LoginAsync(QuotesApiFactory.TestUserEmail);
        var quote = await CreateQuoteAsync(token);

        using var response = await DeleteQuoteAsync(quote.Id, token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True((await LoadAsync(quote.Id)).IsDeleted);
    }

    [Fact]
    public async Task NonOwner_AnotherInternalUser_Gets403_AndTheQuoteIsUnchanged()
    {
        var owner = await LoginAsync(QuotesApiFactory.TestUserEmail);
        var other = await LoginAsync("someone.else@example.test");
        var quote = await CreateQuoteAsync(owner);
        var before = await LoadAsync(quote.Id);

        using var response = await DeleteQuoteAsync(quote.Id, other);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(response.Headers.WwwAuthenticate);
        await AssertUnchangedAsync(before);

        // The owner can still delete it afterwards.
        using var byOwner = await DeleteQuoteAsync(quote.Id, owner);
        Assert.Equal(HttpStatusCode.NoContent, byOwner.StatusCode);
    }

    [Fact]
    public async Task Owner_EntraUser_CanDeleteOwnQuote_EvenIfOidLetterCaseDiffers()
    {
        var quote = await CreateQuoteAsync(EntraUser(EntraUserA.ToUpperInvariant()));

        using var response = await DeleteQuoteAsync(quote.Id, EntraUser(EntraUserA));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task NonOwner_AnotherEntraUser_Gets403()
    {
        var quote = await CreateQuoteAsync(EntraUser(EntraUserA));
        var before = await LoadAsync(quote.Id);

        using var response = await DeleteQuoteAsync(quote.Id, EntraUser(EntraUserB));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await AssertUnchangedAsync(before);
    }

    [Fact]
    public async Task InternalAndEntraIdentities_NeverMatch_EvenWithTheSameSubject()
    {
        // The internal test user's "sub" is its user ID. An Entra token whose "sub"
        // is the same string must not be treated as the same person, and neither
        // may the internal user delete the Entra user's quote.
        var internalToken = await LoginAsync(QuotesApiFactory.TestUserEmail);
        var internalUserId = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(internalToken).Subject;
        var internalQuote = await CreateQuoteAsync(internalToken);
        var entraToken = TestJwt.CreateEntra(_factory, subject: internalUserId, objectId: EntraUserA);
        var entraQuote = await CreateQuoteAsync(entraToken);

        using var entraDeletesInternal = await DeleteQuoteAsync(internalQuote.Id, entraToken);
        using var internalDeletesEntra = await DeleteQuoteAsync(entraQuote.Id, internalToken);

        Assert.Equal(HttpStatusCode.Forbidden, entraDeletesInternal.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, internalDeletesEntra.StatusCode);
        Assert.Equal(2, await CountQuotesAsync(includeDeleted: false));
    }

    [Fact]
    public async Task AppOnlyIdentity_CanDeleteOnlyQuotesItCreated()
    {
        var appQuote = await CreateQuoteAsync(EntraApp(EntraAppA));
        var userQuote = await CreateQuoteAsync(EntraUser(EntraUserA));

        using var otherApp = await DeleteQuoteAsync(appQuote.Id, EntraApp(EntraAppB));
        using var userDeletesApps = await DeleteQuoteAsync(appQuote.Id, EntraUser(EntraUserA));
        using var appDeletesUsers = await DeleteQuoteAsync(userQuote.Id, EntraApp(EntraAppA));
        using var sameApp = await DeleteQuoteAsync(appQuote.Id, EntraApp(EntraAppA));

        Assert.Equal(HttpStatusCode.Forbidden, otherApp.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, userDeletesApps.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, appDeletesUsers.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, sameApp.StatusCode);
        Assert.False((await LoadAsync(userQuote.Id)).IsDeleted);
    }

    [Fact]
    public async Task LegacyQuoteWithoutOwner_CannotBeDeletedByAnyone_ButIsStillReadable()
    {
        // As left by the AddQuoteOwner migration: OwnerId is NULL.
        var legacyId = await InsertLegacyQuoteAsync();
        var before = await LoadAsync(legacyId);

        using var internalUser = await DeleteQuoteAsync(legacyId, await LoginAsync(QuotesApiFactory.TestUserEmail));
        using var entraUser = await DeleteQuoteAsync(legacyId, EntraUser(EntraUserA));
        using var app = await DeleteQuoteAsync(legacyId, EntraApp(EntraAppA));
        using var read = await Client.GetAsync($"/api/quotes/{legacyId}", Ct);

        Assert.All(new[] { internalUser, entraUser, app },
            response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        await AssertUnchangedAsync(before);
    }

    [Fact]
    public async Task MissingQuote_Returns404()
    {
        using var response = await DeleteQuoteAsync(424242, await LoginAsync(QuotesApiFactory.TestUserEmail));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AlreadyDeletedQuote_Returns404_ForOwnerAndNonOwner()
    {
        var owner = await LoginAsync(QuotesApiFactory.TestUserEmail);
        var quote = await CreateQuoteAsync(owner);
        using var first = await DeleteQuoteAsync(quote.Id, owner);

        using var ownerAgain = await DeleteQuoteAsync(quote.Id, owner);
        using var nonOwner = await DeleteQuoteAsync(quote.Id, EntraUser(EntraUserB));

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, ownerAgain.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, nonOwner.StatusCode);
    }

    [Fact]
    public async Task OwnerWithoutTheEditPermission_Gets403_FromCanEditQuotes()
    {
        // Both policies apply to DELETE: owning the quote is not enough.
        var login = await LoginAsync(QuotesApiFactory.TestUserEmail);
        var quote = await CreateQuoteAsync(login);
        var ownerId = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(login).Subject;
        var before = await LoadAsync(quote.Id);

        using var response = await DeleteQuoteAsync(quote.Id,
            TestJwt.Create(_factory, subject: ownerId, includeEditPermission: false));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await AssertUnchangedAsync(before);
    }

    // ---- Ownership comes from validated claims only ----

    [Fact]
    public async Task OwnerSuppliedInTheRequestBody_IsIgnored()
    {
        var token = await LoginAsync(QuotesApiFactory.TestUserEmail);
        var userId = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(token).Subject;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new Dictionary<string, string>
            {
                ["author"] = "Ada",
                ["text"] = "Tries to choose its owner.",
                ["ownerId"] = $"entra:{QuotesApiFactory.EntraTenantId}:{EntraUserA}",
                ["OwnerId"] = "internal:999"
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await Client.SendAsync(request, Ct);
        var quote = (await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct))!;

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal($"internal:{userId}", (await LoadAsync(quote.Id)).OwnerId);
        using var claimedOwner = await DeleteQuoteAsync(quote.Id, EntraUser(EntraUserA));
        Assert.Equal(HttpStatusCode.Forbidden, claimedOwner.StatusCode);
    }

    [Fact]
    public async Task StoredOwnerKeys_AreNormalizedAndPrefixedPerIssuer()
    {
        var internalToken = await LoginAsync(QuotesApiFactory.TestUserEmail);
        var userId = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(internalToken).Subject;

        var internalQuote = await CreateQuoteAsync(internalToken);
        var entraQuote = await CreateQuoteAsync(EntraUser(EntraUserA.ToUpperInvariant()));

        Assert.Equal($"internal:{userId}", (await LoadAsync(internalQuote.Id)).OwnerId);
        Assert.Equal($"entra:{QuotesApiFactory.EntraTenantId}:{EntraUserA}", (await LoadAsync(entraQuote.Id)).OwnerId);
    }

    [Fact]
    public async Task ResponseShape_DoesNotExposeTheOwner()
    {
        using var response = await PostQuoteAsync(EntraUser(EntraUserA));
        var json = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var body = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(["id", "author", "text"], body.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.DoesNotContain(EntraUserA, json, StringComparison.OrdinalIgnoreCase);
    }

    // ---- Entra tokens without a usable object ID ----

    public static TheoryData<string?, object?> InvalidObjectIds() => new()
    {
        { null, null },                                   // no "oid"
        { "not-a-guid", null },
        { "00000000-0000-0000-0000-000000000000", null }, // empty GUID
        { "{11111111-aaaa-4aaa-8aaa-000000000001}", null }, // not the plain "D" format
        { null, new[] { EntraUserA, EntraUserB } }        // two "oid" claims
    };

    [Theory]
    [MemberData(nameof(InvalidObjectIds))]
    public async Task EntraTokenWithoutAUsableOid_IsRejectedWith401(string? objectId, object? oidArray)
    {
        var token = TestJwt.CreateEntra(_factory, objectId: objectId,
            extraClaims: oidArray is null ? null : new Dictionary<string, object> { ["oid"] = oidArray });

        using var response = await PostQuoteAsync(token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("error=\"invalid_token\"", Assert.Single(response.Headers.WwwAuthenticate).Parameter);
        Assert.Equal(0, await CountQuotesAsync(includeDeleted: true));
    }

    // ---- Internal tokens whose subject is not a user ID ----

    // Signed with the API's key and carrying quotes.edit, so authentication and
    // can-edit-quotes both pass, but OwnerResolver cannot derive an owner from "sub".
    // TokenService never issues such a token; a holder of the signing key could. The
    // endpoint must refuse it instead of failing (500) or creating an unowned quote.
    [Theory]
    [InlineData("not-a-user-id")]
    [InlineData("0")]
    [InlineData("-7")]
    [InlineData("1.5")]
    public async Task CreateQuote_InternalTokenWhoseSubjectIsNotAUserId_Returns403AndSavesNothing(string subject)
    {
        using var response = await PostQuoteAsync(TestJwt.Create(_factory, subject: subject));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(response.Headers.WwwAuthenticate); // authenticated: not a token problem
        Assert.Equal(0, await CountQuotesAsync(includeDeleted: true));
    }

    // ---- Helpers ----

    private string EntraUser(string objectId) => TestJwt.CreateEntra(_factory, objectId: objectId);

    private string EntraApp(string objectId) =>
        TestJwt.CreateEntra(_factory, scopes: null, roles: ["Quotes.Write"], objectId: objectId);

    // Logs in through the real POST /api/auth/login, creating the user if needed.
    private async Task<string> LoginAsync(string email)
    {
        if (email == QuotesApiFactory.TestUserEmail)
            return (await _factory.LoginAsync(Client, Ct)).AccessToken;

        const string password = "a-second-test-user-password";
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            if (await users.GetByEmailAsync(User.NormalizeEmail(email), Ct) is null)
                await users.AddAsync(new User(email, BCrypt.Net.BCrypt.HashPassword(password, 4)), Ct);
        }

        using var response = await Client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<LoginResponse>(Ct))!.AccessToken;
    }

    private Task<HttpResponseMessage> PostQuoteAsync(string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new CreateQuoteRequest("Ada", "A quote with an owner."))
        };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return Client.SendAsync(request, Ct);
    }

    private Task<HttpResponseMessage> DeleteQuoteAsync(int id, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/quotes/{id}");
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return Client.SendAsync(request, Ct);
    }

    private async Task<QuoteResponse> CreateQuoteAsync(string token)
    {
        using var response = await PostQuoteAsync(token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct))!;
    }

    private async Task<Quote> LoadAsync(int id)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        return await db.Quotes.IgnoreQueryFilters().AsNoTracking().SingleAsync(q => q.Id == id, Ct);
    }

    private async Task<int> CountQuotesAsync(bool includeDeleted)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        return includeDeleted
            ? await db.Quotes.IgnoreQueryFilters().CountAsync(Ct)
            : await db.Quotes.CountAsync(Ct);
    }

    // A rejected deletion must not change anything in the row.
    private async Task AssertUnchangedAsync(Quote before)
    {
        var after = await LoadAsync(before.Id);
        Assert.Equal(
            (before.Author, before.Text, before.OwnerId, before.IsDeleted),
            (after.Author, after.Text, after.OwnerId, after.IsDeleted));
        Assert.False(after.IsDeleted);
    }

    private async Task<int> InsertLegacyQuoteAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO Quotes (Author, Text, IsDeleted) VALUES ('Legacy', 'Created before owners were recorded', 0)", Ct);
        return await db.Database.SqlQuery<int>($"SELECT MAX(Id) AS Value FROM Quotes").SingleAsync(Ct);
    }

    // Re-signs an internal token with one extra claim, using the factory's key.
    private string AddClaimToInternalToken(string token, string type, string value)
    {
        var jwt = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(token);
        var payload = jwt.Claims
            .GroupBy(claim => claim.Type)
            .ToDictionary(group => group.Key, group => (object)group.First().Value);
        foreach (var numeric in new[] { "iat", "nbf", "exp" })
            payload[numeric] = long.Parse((string)payload[numeric]);
        payload[type] = value;
        return TestJwt.CreateRaw(payload, _factory.SigningKey);
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        await _factory.DisposeAsync();
    }
}
