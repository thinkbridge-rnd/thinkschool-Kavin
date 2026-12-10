using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Repositories;
using Xunit;

namespace Quotes.Tests.Integration;

// Day 3 piece 3: every collection mutation is protected by named policies.
//   POST   /api/collections                          can-edit-quotes            (201)
//   POST   /api/collections/{id}/items               can-edit-quotes + can-modify-own-collection (200)
//   DELETE /api/collections/{id}/items/{quoteId}     can-edit-quotes + can-modify-own-collection (204)
//   GET    /api/collections/{id}                     public, no owner in the response
public sealed class CollectionAuthorizationTests : IAsyncDisposable
{
    private const string EntraUserA = "11111111-aaaa-4aaa-8aaa-000000000001";
    private const string EntraUserB = "11111111-bbbb-4bbb-8bbb-000000000002";
    private const string EntraAppA = "22222222-aaaa-4aaa-8aaa-000000000003";

    private readonly QuotesApiFactory _factory = new();
    private HttpClient? _client;

    private HttpClient Client => _client ??= _factory.CreateClient();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- 401: anonymous ----

    [Fact]
    public async Task Anonymous_EveryCollectionMutation_Returns401_AndChangesNothing()
    {
        var (collectionId, quoteId, before) = await SeedOwnedCollectionWithOneItemAsync();
        var otherQuote = await CreateQuoteAsync(await InternalTokenAsync());

        using var create = await CreateCollectionAsync(token: null);
        using var add = await AddItemAsync(collectionId, otherQuote, token: null);
        using var remove = await RemoveItemAsync(collectionId, quoteId, token: null);

        Assert.All(new[] { create, add, remove }, response =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        });
        Assert.Equal(1, await CountCollectionsAsync());
        Assert.Equal(before, await SnapshotAsync(collectionId));
    }

    // ---- 403: authenticated, wrong policy ----

    public static TheoryData<string> CallersWithoutEditPermission() => new()
    {
        "internal-without-permission",
        "entra-delegated-Quotes.Read",
        "entra-app-Quotes.Read"
    };

    [Theory]
    [MemberData(nameof(CallersWithoutEditPermission))]
    public async Task WithoutTheEditPermission_EveryCollectionMutation_Returns403_AndChangesNothing(string caller)
    {
        var (collectionId, quoteId, before) = await SeedOwnedCollectionWithOneItemAsync();
        var otherQuote = await CreateQuoteAsync(await InternalTokenAsync());
        var token = await TokenWithoutPermissionAsync(caller);

        using var create = await CreateCollectionAsync(token);
        using var add = await AddItemAsync(collectionId, otherQuote, token);
        using var remove = await RemoveItemAsync(collectionId, quoteId, token);

        Assert.All(new[] { create, add, remove }, response =>
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Empty(response.Headers.WwwAuthenticate); // the token is fine; the action is not
        });
        Assert.Equal(1, await CountCollectionsAsync());
        Assert.Equal(before, await SnapshotAsync(collectionId));
    }

    [Fact]
    public async Task OwnerWithoutTheEditPermission_Gets403()
    {
        // Owning the collection is not enough: both policies apply.
        var (collectionId, quoteId, before) = await SeedOwnedCollectionWithOneItemAsync();
        var token = TestJwt.Create(_factory, subject: await TestUserIdAsync(), includeEditPermission: false);

        using var remove = await RemoveItemAsync(collectionId, quoteId, token);

        Assert.Equal(HttpStatusCode.Forbidden, remove.StatusCode);
        Assert.Equal(before, await SnapshotAsync(collectionId));
    }

    // ---- 200 / 201 / 204: owner with the correct policies ----

    [Fact]
    public async Task InternalOwner_CreatesCollection_AddsItemWith200_AndRemovesItWith204()
    {
        var token = await InternalTokenAsync();
        var quote = await CreateQuoteAsync(token);

        using var created = await CreateCollectionAsync(token);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var collection = (await created.Content.ReadFromJsonAsync<CollectionResponse>(Ct))!;

        using var added = await AddItemAsync(collection.Id, quote, token);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var afterAdd = (await added.Content.ReadFromJsonAsync<CollectionResponse>(Ct))!;
        Assert.Equal(quote, Assert.Single(afterAdd.Items).QuoteId);

        using var removed = await RemoveItemAsync(collection.Id, quote, token);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Empty((await LoadCollectionAsync(collection.Id)).Items);
    }

    public static TheoryData<string> EntraOwners() => new() { "entra-user", "entra-app" };

    [Theory]
    [MemberData(nameof(EntraOwners))]
    public async Task EntraOwner_CreatesCollection_AddsItemWith200_AndRemovesItWith204(string caller)
    {
        var token = caller == "entra-user" ? EntraUser(EntraUserA) : EntraApp(EntraAppA);
        var quote = await CreateQuoteAsync(token);
        var collectionId = await CreateCollectionIdAsync(token);

        using var added = await AddItemAsync(collectionId, quote, token);
        using var removed = await RemoveItemAsync(collectionId, quote, token);

        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        var expectedOwner = $"entra:{QuotesApiFactory.EntraTenantId}:{(caller == "entra-user" ? EntraUserA : EntraAppA)}";
        Assert.Equal(expectedOwner, (await LoadCollectionAsync(collectionId)).OwnerId);
    }

    // ---- 403: authenticated, not the owner ----

    [Fact]
    public async Task NonOwner_AnotherInternalUser_Gets403_AndTheCollectionIsUnchanged()
    {
        var (collectionId, quoteId, before) = await SeedOwnedCollectionWithOneItemAsync();
        var other = await LoginOtherInternalUserAsync();
        var otherQuote = await CreateQuoteAsync(other);

        using var add = await AddItemAsync(collectionId, otherQuote, other);
        using var remove = await RemoveItemAsync(collectionId, quoteId, other);

        Assert.Equal(HttpStatusCode.Forbidden, add.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, remove.StatusCode);
        Assert.Equal(before, await SnapshotAsync(collectionId)); // items and Version unchanged
    }

    [Fact]
    public async Task NonOwner_EntraUsers_Get403_InBothDirections()
    {
        var internalOwned = await SeedOwnedCollectionWithOneItemAsync();
        var entraCollection = await CreateCollectionIdAsync(EntraUser(EntraUserA));
        var quote = await CreateQuoteAsync(EntraUser(EntraUserB));

        using var otherEntraUser = await AddItemAsync(entraCollection, quote, EntraUser(EntraUserB));
        using var entraOnInternal = await RemoveItemAsync(
            internalOwned.CollectionId, internalOwned.QuoteId, EntraUser(EntraUserA));
        using var internalOnEntra = await AddItemAsync(entraCollection, quote, await InternalTokenAsync());

        Assert.All(new[] { otherEntraUser, entraOnInternal, internalOnEntra },
            response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
        Assert.Empty((await LoadCollectionAsync(entraCollection)).Items);
        Assert.Equal(internalOwned.Before, await SnapshotAsync(internalOwned.CollectionId));
    }

    [Fact]
    public async Task InternalAndEntraIdentities_NeverMatch_EvenWithTheSameSubject()
    {
        var (collectionId, quoteId, before) = await SeedOwnedCollectionWithOneItemAsync();
        var lookalike = TestJwt.CreateEntra(_factory, subject: await TestUserIdAsync(), objectId: EntraUserA);

        using var response = await RemoveItemAsync(collectionId, quoteId, lookalike);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(before, await SnapshotAsync(collectionId));
    }

    [Fact]
    public async Task NonOwner_IsRefusedBeforeTheQuoteIsLookedUp()
    {
        // A non-owner learns nothing from the collection: even a missing quote gives 403.
        var (collectionId, _, before) = await SeedOwnedCollectionWithOneItemAsync();

        using var add = await AddItemAsync(collectionId, 424242, EntraUser(EntraUserB));
        using var remove = await RemoveItemAsync(collectionId, 424242, EntraUser(EntraUserB));

        Assert.Equal(HttpStatusCode.Forbidden, add.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, remove.StatusCode);
        Assert.Equal(before, await SnapshotAsync(collectionId));
    }

    [Fact]
    public async Task MissingCollection_Returns404_ForACallerWithThePermission()
    {
        var token = await InternalTokenAsync();
        var quote = await CreateQuoteAsync(token);

        using var add = await AddItemAsync(999, quote, token);
        using var remove = await RemoveItemAsync(999, quote, token);

        Assert.Equal(HttpStatusCode.NotFound, add.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, remove.StatusCode);
    }

    // ---- Legacy collections (OwnerId NULL after the migration) ----

    [Fact]
    public async Task LegacyCollection_IsReadable_ButCannotBeModifiedByAnyone()
    {
        var quoteId = await CreateQuoteAsync(await InternalTokenAsync());
        var newQuote = await CreateQuoteAsync(await InternalTokenAsync());
        var legacyId = await InsertLegacyCollectionAsync(quoteId);
        var before = await SnapshotAsync(legacyId);

        using var read = await Client.GetAsync($"/api/collections/{legacyId}", Ct);
        var callers = new[] { await InternalTokenAsync(), EntraUser(EntraUserA), EntraApp(EntraAppA) };
        var responses = new List<HttpResponseMessage>();
        foreach (var token in callers)
        {
            responses.Add(await AddItemAsync(legacyId, newQuote, token));
            responses.Add(await RemoveItemAsync(legacyId, quoteId, token));
        }

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var body = (await read.Content.ReadFromJsonAsync<CollectionResponse>(Ct))!;
        Assert.Equal(("Legacy favourites", quoteId), (body.Name, Assert.Single(body.Items).QuoteId));
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
        Assert.Equal(before, await SnapshotAsync(legacyId));
        responses.ForEach(response => response.Dispose());
    }

    // ---- Ownership comes from validated claims only ----

    [Fact]
    public async Task OwnerIdInTheRequestBody_IsIgnored()
    {
        var token = await InternalTokenAsync();
        var claimedOwner = $"entra:{QuotesApiFactory.EntraTenantId}:{EntraUserA}";
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/collections")
        {
            Content = JsonContent.Create(new Dictionary<string, object>
            {
                ["name"] = "Mine, not theirs",
                ["ownerId"] = claimedOwner,
                ["OwnerId"] = 42
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await Client.SendAsync(request, Ct);
        var collection = (await response.Content.ReadFromJsonAsync<CollectionResponse>(Ct))!;

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal($"internal:{await TestUserIdAsync()}", (await LoadCollectionAsync(collection.Id)).OwnerId);
        var quote = await CreateQuoteAsync(token);
        using var byClaimedOwner = await AddItemAsync(collection.Id, quote, EntraUser(EntraUserA));
        Assert.Equal(HttpStatusCode.Forbidden, byClaimedOwner.StatusCode);
    }

    [Fact]
    public async Task Responses_DoNotExposeTheOwner()
    {
        var token = EntraUser(EntraUserA);
        using var created = await CreateCollectionAsync(token);
        var id = (await created.Content.ReadFromJsonAsync<CollectionResponse>(Ct))!.Id;
        using var read = await Client.GetAsync($"/api/collections/{id}", Ct);

        foreach (var response in new[] { created, read })
        {
            var json = await response.Content.ReadAsStringAsync(Ct);
            using var document = System.Text.Json.JsonDocument.Parse(json);
            Assert.Equal(["id", "name", "items"], document.RootElement.EnumerateObject().Select(p => p.Name));
            Assert.DoesNotContain(EntraUserA, json, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---- Expired and unusable tokens on collection endpoints ----

    [Fact]
    public async Task ExpiredInternalAccessToken_Returns401_AndChangesNothing()
    {
        var (collectionId, quoteId, before) = await SeedOwnedCollectionWithOneItemAsync();
        var token = await InternalTokenAsync();

        _factory.Clock.Advance(TimeSpan.FromMinutes(15)); // exp is exclusive; internal clock skew is zero
        using var response = await RemoveItemAsync(collectionId, quoteId, token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("error=\"invalid_token\"", Assert.Single(response.Headers.WwwAuthenticate).Parameter);
        Assert.Equal(before, await SnapshotAsync(collectionId));
    }

    [Fact]
    public async Task ExpiredEntraAccessToken_BeyondClockSkew_Returns401()
    {
        var token = EntraUser(EntraUserA);
        var collectionId = await CreateCollectionIdAsync(token);
        var quote = await CreateQuoteAsync(token);

        // The test Entra token lives 1 hour; Entra clock skew is 120 s.
        _factory.Clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(121));
        using var response = await AddItemAsync(collectionId, quote, token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty((await LoadCollectionAsync(collectionId)).Items);
    }

    [Fact]
    public async Task EntraTokenWithoutOid_Returns401_OnCreate()
    {
        using var response = await CreateCollectionAsync(TestJwt.CreateEntra(_factory, objectId: null));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await CountCollectionsAsync());
    }

    // Authenticated and holding quotes.edit, but "sub" is not a user ID, so no owner
    // can be derived. The collection must not be created (403, not 500).
    [Theory]
    [InlineData("not-a-user-id")]
    [InlineData("0")]
    [InlineData("-7")]
    [InlineData("1.5")]
    public async Task CreateCollection_InternalTokenWhoseSubjectIsNotAUserId_Returns403AndSavesNothing(string subject)
    {
        using var response = await CreateCollectionAsync(TestJwt.Create(_factory, subject: subject));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(response.Headers.WwwAuthenticate);
        Assert.Equal(0, await CountCollectionsAsync());
    }

    // ---- Helpers ----

    private string EntraUser(string objectId) => TestJwt.CreateEntra(_factory, objectId: objectId);

    private string EntraApp(string objectId) =>
        TestJwt.CreateEntra(_factory, scopes: null, roles: ["Quotes.Write"], objectId: objectId);

    private async Task<string> InternalTokenAsync() => (await _factory.LoginAsync(Client, Ct)).AccessToken;

    private async Task<string> TestUserIdAsync() =>
        new JsonWebToken(await InternalTokenAsync()).Subject;

    private async Task<string> TokenWithoutPermissionAsync(string caller) => caller switch
    {
        "internal-without-permission" => TestJwt.Create(_factory, subject: await TestUserIdAsync(), includeEditPermission: false),
        "entra-delegated-Quotes.Read" => TestJwt.CreateEntra(_factory, scopes: "Quotes.Read", objectId: EntraUserA),
        "entra-app-Quotes.Read" => TestJwt.CreateEntra(_factory, scopes: null, roles: ["Quotes.Read"], objectId: EntraAppA),
        _ => throw new ArgumentOutOfRangeException(nameof(caller))
    };

    // A second internal user, logged in through the real POST /api/auth/login.
    private async Task<string> LoginOtherInternalUserAsync()
    {
        const string email = "collection.other@example.test";
        const string password = "another-test-user-password";
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            await users.AddAsync(new User(email, BCrypt.Net.BCrypt.HashPassword(password, 4)), Ct);
        }

        using var response = await Client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var token = (await response.Content.ReadFromJsonAsync<LoginResponse>(Ct))!.AccessToken;
        Assert.NotEqual(await TestUserIdAsync(), new JsonWebToken(token).Subject);
        return token;
    }

    private Task<HttpResponseMessage> CreateCollectionAsync(string? token) =>
        SendAsync(HttpMethod.Post, "/api/collections", token, new CreateCollectionRequest("Favourites"));

    private Task<HttpResponseMessage> AddItemAsync(int collectionId, int quoteId, string? token) =>
        SendAsync(HttpMethod.Post, $"/api/collections/{collectionId}/items", token, new AddCollectionItemRequest(quoteId));

    private Task<HttpResponseMessage> RemoveItemAsync(int collectionId, int quoteId, string? token) =>
        SendAsync(HttpMethod.Delete, $"/api/collections/{collectionId}/items/{quoteId}", token, body: null);

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? token, object? body)
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null)
            request.Content = JsonContent.Create(body, body.GetType());
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return Client.SendAsync(request, Ct);
    }

    private async Task<int> CreateCollectionIdAsync(string token)
    {
        using var response = await CreateCollectionAsync(token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CollectionResponse>(Ct))!.Id;
    }

    private async Task<int> CreateQuoteAsync(string token)
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/quotes", token,
            new CreateQuoteRequest("Ada", $"Quote {Guid.NewGuid():N}"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct))!.Id;
    }

    // A collection owned by the internal test user, with one item, created through the API.
    private async Task<(int CollectionId, int QuoteId, string Before)> SeedOwnedCollectionWithOneItemAsync()
    {
        var token = await InternalTokenAsync();
        var quoteId = await CreateQuoteAsync(token);
        var collectionId = await CreateCollectionIdAsync(token);
        using var added = await AddItemAsync(collectionId, quoteId, token);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        return (collectionId, quoteId, await SnapshotAsync(collectionId));
    }

    // As left by the SecureCollectionOwner migration: OwnerId NULL, items kept.
    private async Task<int> InsertLegacyCollectionAsync(int quoteId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var version = Guid.NewGuid();
        var addedAt = _factory.Clock.UtcNow;
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO Collections (Name, OwnerId, Version) VALUES ('Legacy favourites', NULL, {version})", Ct);
        var id = await db.Database.SqlQuery<int>($"SELECT MAX(Id) AS Value FROM Collections").SingleAsync(Ct);
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO CollectionItems (CollectionId, QuoteId, AddedAt) VALUES ({id}, {quoteId}, {addedAt})", Ct);
        return id;
    }

    private async Task<Collection> LoadCollectionAsync(int id)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        return await db.Collections.AsNoTracking().SingleAsync(c => c.Id == id, Ct);
    }

    private async Task<int> CountCollectionsAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<QuoteDbContext>().Collections.CountAsync(Ct);
    }

    // Everything a mutation could change: name, owner, concurrency Version and every item.
    private async Task<string> SnapshotAsync(int collectionId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var root = await db.Database.SqlQuery<string>(
            $"SELECT Name || '|' || IFNULL(OwnerId, '<null>') || '|' || Version AS Value FROM Collections WHERE Id = {collectionId}")
            .SingleAsync(Ct);
        var items = await db.Database.SqlQuery<string>(
            $"SELECT QuoteId || '@' || AddedAt AS Value FROM CollectionItems WHERE CollectionId = {collectionId} ORDER BY QuoteId")
            .ToListAsync(Ct);
        return root + " [" + string.Join(", ", items) + "]";
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        await _factory.DisposeAsync();
    }
}
