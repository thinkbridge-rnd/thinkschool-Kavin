using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using QuotesApi.Data;
using QuotesApi.Middleware;
using QuotesApi.Models;
using QuotesApi.Repositories;
using Xunit;

namespace Quotes.Tests.Integration;

public sealed class CollectionApiTests : IAsyncLifetime
{
    private readonly QuotesApiFactory _factory = QuotesApiFactory.ForCurrentTest();
    private HttpClient? _client;

    private HttpClient Client => _client ?? throw new InvalidOperationException("InitializeAsync has not run.");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Logs in through the real POST /api/auth/login before each test. Requests
    // still pass through the real JwtBearer handler and RequireAuthorization().
    public async ValueTask InitializeAsync() =>
        _client = await _factory.CreateAuthenticatedClientAsync(Ct);

    [Fact]
    public async Task CreateCollection_ReturnsLocationThatCanBeRead()
    {
        using var response = await Client.PostAsJsonAsync(
            "/api/collections", new CreateCollectionRequest("Favorite quotes"), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var collection = await ReadJsonAsync<CollectionResponse>(response);
        Assert.True(collection.Id > 0);
        Assert.Equal("Favorite quotes", collection.Name);
        Assert.Empty(collection.Items);
        Assert.Equal($"/api/collections/{collection.Id}", response.Headers.Location?.OriginalString);

        using var lookup = await Client.GetAsync(response.Headers.Location, Ct);
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        var saved = await ReadJsonAsync<CollectionResponse>(lookup);
        Assert.Equal(collection.Id, saved.Id);
        Assert.Equal(collection.Name, saved.Name);
        Assert.Empty(saved.Items);
    }

    [Fact]
    public async Task GetMissingCollection_ReturnsNotFound()
    {
        using var response = await Client.GetAsync("/api/collections/999", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AddQuote_ReturnsUpdatedCollection()
    {
        var collection = await CreateCollectionAsync();
        var quote = await CreateQuoteAsync();

        using var response = await AddQuoteAsync(collection.Id, quote.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await ReadJsonAsync<CollectionResponse>(response);
        Assert.Equal(collection.Id, updated.Id);
        var item = Assert.Single(updated.Items);
        Assert.Equal(quote.Id, item.QuoteId);
        Assert.NotEqual(default(DateTimeOffset), item.AddedAt);
    }

    [Fact]
    public async Task AddQuote_PersistsTheInjectedClockTimestamp()
    {
        var collection = await CreateCollectionAsync();
        var quote = await CreateQuoteAsync();

        using var response = await AddQuoteAsync(collection.Id, quote.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var added = Assert.Single((await ReadJsonAsync<CollectionResponse>(response)).Items);
        Assert.Equal(_factory.Clock.UtcNow, added.AddedAt);

        using var lookup = await Client.GetAsync($"/api/collections/{collection.Id}", Ct);
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        var saved = Assert.Single((await ReadJsonAsync<CollectionResponse>(lookup)).Items);
        Assert.Equal(_factory.Clock.UtcNow, saved.AddedAt);
        Assert.Equal(TimeSpan.Zero, saved.AddedAt.Offset);
    }

    [Fact]
    public async Task AddDuplicateQuote_ReturnsProblemDetailsAndDoesNotChangeSavedItems()
    {
        var collection = await CreateCollectionAsync();
        var quote = await CreateQuoteAsync();
        using var firstResponse = await AddQuoteAsync(collection.Id, quote.Id);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        var first = Assert.Single((await ReadJsonAsync<CollectionResponse>(firstResponse)).Items);

        using var duplicateResponse = await AddQuoteAsync(collection.Id, quote.Id);

        var problem = await AssertProblemAsync(duplicateResponse, HttpStatusCode.BadRequest);
        Assert.Equal("This quote is already in the collection.", problem.Detail);
        var saved = Assert.Single((await LoadCollectionAsync(collection.Id)).Items);
        Assert.Equal(new CollectionItem(first.QuoteId, first.AddedAt), saved);
    }

    [Fact]
    [FileDatabase("Concurrent requests write on separate connections; the result must reflect SQLite's database write lock, as in production, not shared-cache table locking.")]
    public async Task SimultaneousAddsOfSameQuote_ReturnConflictAndSaveOneItem()
    {
        var collection = await CreateCollectionAsync();
        var quote = await CreateQuoteAsync();
        _factory.CoordinateNextTwoSaves();

        var firstRequest = AddQuoteAsync(collection.Id, quote.Id);
        var secondRequest = AddQuoteAsync(collection.Id, quote.Id);
        await Task.WhenAll(firstRequest, secondRequest);
        using var first = await firstRequest;
        using var second = await secondRequest;

        var succeeded = Assert.Single(new[] { first, second }, response => response.StatusCode == HttpStatusCode.OK);
        var conflict = first == succeeded ? second : first;
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict);

        var saved = await LoadCollectionAsync(collection.Id);
        Assert.Equal(quote.Id, Assert.Single(saved.Items).QuoteId);
    }

    [Fact]
    public async Task AddQuote_WithUnrelatedDatabaseConstraintFailure_ReturnsServerError()
    {
        var collection = await CreateCollectionAsync();
        var quote = await CreateQuoteAsync();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER RejectTestInsert BEFORE INSERT ON CollectionItems
                BEGIN
                    SELECT RAISE(ABORT, 'Unrelated database constraint');
                END
                """, Ct);
        }

        using var response = await AddQuoteAsync(collection.Id, quote.Id);

        await AssertProblemAsync(response, HttpStatusCode.InternalServerError);
        Assert.Empty((await LoadCollectionAsync(collection.Id)).Items);
    }

    [Fact]
    public async Task CreateCollection_WithInvalidName_ReturnsBadRequest()
    {
        using var response = await Client.PostAsJsonAsync(
            "/api/collections", new CreateCollectionRequest(" "), Ct);

        var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal("Collection name is required.", problem.Detail);
    }

    [Fact]
    public async Task AddQuote_ToMissingCollection_ReturnsNotFound()
    {
        var quote = await CreateQuoteAsync();

        using var response = await AddQuoteAsync(999, quote.Id);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AddMissingQuote_ReturnsNotFound()
    {
        var collection = await CreateCollectionAsync();

        using var response = await AddQuoteAsync(collection.Id, 999);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task RemoveQuote_ReturnsNoContentThenNotFoundAfterRemoval()
    {
        var collection = await CreateCollectionAsync();
        var quote = await CreateQuoteAsync();
        using var added = await AddQuoteAsync(collection.Id, quote.Id);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var url = $"/api/collections/{collection.Id}/items/{quote.Id}";

        using var response = await Client.DeleteAsync(url, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Ct));
        Assert.Empty((await LoadCollectionAsync(collection.Id)).Items);
        using var secondResponse = await Client.DeleteAsync(url, Ct);
        Assert.Equal(HttpStatusCode.NotFound, secondResponse.StatusCode);
    }

    [Fact]
    [FileDatabase("Concurrent requests write on separate connections; the result must reflect SQLite's database write lock, as in production, not shared-cache table locking.")]
    public async Task ConcurrentRequests_CannotAddMoreThanFiftyItems()
    {
        var (collectionId, firstQuoteId, secondQuoteId) = await SeedCollectionWithOneFreeSlotAsync();
        _factory.CoordinateNextTwoSaves();

        var firstRequest = AddQuoteAsync(collectionId, firstQuoteId);
        var secondRequest = AddQuoteAsync(collectionId, secondQuoteId);
        await Task.WhenAll(firstRequest, secondRequest);
        using var first = await firstRequest;
        using var second = await secondRequest;

        var succeeded = Assert.Single(new[] { first, second }, response => response.StatusCode == HttpStatusCode.OK);
        var conflict = first == succeeded ? second : first;
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict);

        var saved = await LoadCollectionAsync(collectionId);
        Assert.Equal(50, saved.Items.Count);
        var lastItem = Assert.Single(saved.Items, item => item.QuoteId == firstQuoteId || item.QuoteId == secondQuoteId);
        Assert.Equal(first == succeeded ? firstQuoteId : secondQuoteId, lastItem.QuoteId);
    }

    [Fact]
    public async Task ExistingQuoteEndpoints_CanCreateListGetAndDeleteQuote()
    {
        var quote = await CreateQuoteAsync();

        using var list = await Client.GetAsync("/api/quotes", Ct);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Contains(await ReadJsonAsync<List<QuoteResponse>>(list), item => item.Id == quote.Id);
        using var get = await Client.GetAsync($"/api/quotes/{quote.Id}", Ct);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(quote.Text, (await ReadJsonAsync<QuoteResponse>(get)).Text);
        using var delete = await Client.DeleteAsync($"/api/quotes/{quote.Id}", Ct);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        using var missing = await Client.GetAsync($"/api/quotes/{quote.Id}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task MalformedRequests_InDevelopment_ReturnBadRequest()
    {
        using var developmentFactory = _factory.WithWebHostBuilder(builder => builder.UseEnvironment("Development"));
        using var client = developmentFactory.CreateClient();
        // POST /api/quotes requires authentication, so without a token the request
        // stops at 401 before the body is read. The derived factory keeps the same
        // signing key, issuer, audience and clock, so this internal token is valid
        // and the malformed body reaches model binding.
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TestJwt.Create(_factory));
        using var invalidPage = await client.GetAsync("/api/quotes?page=abc", Ct);
        using var invalidJson = await client.PostAsync(
            "/api/quotes", new StringContent("{", Encoding.UTF8, "application/json"), Ct);

        await AssertProblemAsync(invalidPage, HttpStatusCode.BadRequest);
        await AssertProblemAsync(invalidJson, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task BadHttpRequestException_PreservesStatusCode()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var middleware = new ExceptionMiddleware(
            _ => throw new BadHttpRequestException("Request too large", StatusCodes.Status413PayloadTooLarge),
            NullLogger<ExceptionMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status413PayloadTooLarge, context.Response.StatusCode);
        Assert.Equal("application/problem+json", context.Response.ContentType);
        context.Response.Body.Position = 0;
        var problem = await System.Text.Json.JsonSerializer.DeserializeAsync<ProblemDetails>(
            context.Response.Body, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web), Ct);
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, problem?.Status);
    }

    private async Task<CollectionResponse> CreateCollectionAsync()
    {
        using var response = await Client.PostAsJsonAsync(
            "/api/collections", new CreateCollectionRequest("Favorite quotes"), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadJsonAsync<CollectionResponse>(response);
    }

    private async Task<QuoteResponse> CreateQuoteAsync()
    {
        using var response = await Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "A quote for testing."), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadJsonAsync<QuoteResponse>(response);
    }

    private Task<HttpResponseMessage> AddQuoteAsync(int collectionId, int quoteId) =>
        Client.PostAsJsonAsync($"/api/collections/{collectionId}/items", new AddCollectionItemRequest(quoteId), Ct);

    private async Task<Collection> LoadCollectionAsync(int id)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ICollectionRepository>();
        return Assert.IsType<Collection>(await repository.GetByIdAsync(id, Ct));
    }

    private async Task<(int CollectionId, int FirstQuoteId, int SecondQuoteId)> SeedCollectionWithOneFreeSlotAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var quotes = Enumerable.Range(1, 51)
            .Select(number => Quote.Create("Ada", $"Quote {number}", "internal:1").Value)
            .ToArray();
        db.Quotes.AddRange(quotes);
        await db.SaveChangesAsync(Ct);

        // Owned by the logged-in test user, so the requests below pass can-modify-own-collection.
        var collection = new Collection("Nearly full collection", await _factory.TestUserOwnerIdAsync(Ct));
        foreach (var quote in quotes.Take(49))
            collection.AddItem(quote.Id, _factory.Clock.UtcNow);

        var repository = scope.ServiceProvider.GetRequiredService<ICollectionRepository>();
        await repository.AddAsync(collection, Ct);
        return (collection.Id, quotes[49].Id, quotes[50].Id);
    }

    private static async Task<ProblemDetails> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await ReadJsonAsync<ProblemDetails>(response);
        Assert.Equal((int)status, problem.Status);
        return problem;
    }

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response) =>
        Assert.IsType<T>(await response.Content.ReadFromJsonAsync<T>(Ct));

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        await _factory.DisposeAsync();
    }
}
