using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Repositories;
using Xunit;

namespace Quotes.Tests.Integration;

public sealed class QuoteApiTests : IAsyncLifetime
{
    private readonly QuotesApiFactory _factory = new();
    private HttpClient? _client;

    private HttpClient Client => _client ?? throw new InvalidOperationException("InitializeAsync has not run.");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Logs in through the real POST /api/auth/login before each test. Requests
    // still pass through the real JwtBearer handler and RequireAuthorization().
    public async ValueTask InitializeAsync() =>
        _client = await _factory.CreateAuthenticatedClientAsync(Ct);

    [Fact]
    public async Task Post_ValidQuote_Returns201WithTrimmedQuoteAndLocation()
    {
        using var response = await Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("  Ada ", " Small steps count. "), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var quote = await ReadJsonAsync<QuoteResponse>(response);
        Assert.True(quote.Id > 0);
        Assert.Equal("Ada", quote.Author);
        Assert.Equal("Small steps count.", quote.Text);
        Assert.Equal($"/api/quotes/{quote.Id}", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task QuoteJson_KeepsTheOriginalIdAuthorTextShape()
    {
        using var created = await Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Small steps count."), Ct);
        using var createdJson = await ReadJsonDocumentAsync(created);
        var id = createdJson.RootElement.GetProperty("id").GetInt32();
        using var single = await Client.GetAsync($"/api/quotes/{id}", Ct);
        using var singleJson = await ReadJsonDocumentAsync(single);
        using var list = await Client.GetAsync("/api/quotes", Ct);
        using var listJson = await ReadJsonDocumentAsync(list);

        string[] expected = ["id", "author", "text"];
        Assert.Equal(expected, PropertyNames(createdJson.RootElement));
        Assert.Equal(expected, PropertyNames(singleJson.RootElement));
        Assert.Equal(expected, PropertyNames(Assert.Single(listJson.RootElement.EnumerateArray())));
    }

    [Theory]
    [InlineData(null, "Valid text", new[] { "author" })]
    [InlineData("", "Valid text", new[] { "author" })]
    [InlineData("   ", "Valid text", new[] { "author" })]
    [InlineData("Ada", null, new[] { "text" })]
    [InlineData("Ada", "", new[] { "text" })]
    [InlineData("Ada", "  \t ", new[] { "text" })]
    [InlineData(null, " ", new[] { "author", "text" })]
    public async Task Post_MissingValues_Returns400ValidationProblem(string? author, string? text, string[] expectedKeys)
    {
        using var response = await Client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest(author, text), Ct);

        var problem = await AssertValidationProblemAsync(response);
        Assert.Equal(expectedKeys.Order(), problem.Errors.Keys.Order());
        await AssertNoQuotesSavedAsync();
    }

    [Fact]
    public async Task Post_TooLongAuthorAndText_Returns400WithBothLengthErrors()
    {
        using var response = await Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest(new string('a', 201), new string('t', 1001)), Ct);

        var problem = await AssertValidationProblemAsync(response);
        Assert.Equal(["Author must be 200 characters or fewer."], problem.Errors["author"]);
        Assert.Equal(["Text must be 1000 characters or fewer."], problem.Errors["text"]);
        await AssertNoQuotesSavedAsync();
    }

    [Fact]
    public async Task Post_MaximumLengths_Returns201()
    {
        using var response = await Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest(new string('a', 200), new string('t', 1000)), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Delete_HidesQuoteButKeepsRow_AndRepeatedDeleteReturns404()
    {
        var kept = await CreateQuoteAsync("Kept");
        var deleted = await CreateQuoteAsync("Deleted");

        using var first = await Client.DeleteAsync($"/api/quotes/{deleted.Id}", Ct);
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);

        using var get = await Client.GetAsync($"/api/quotes/{deleted.Id}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);

        using var list = await Client.GetAsync("/api/quotes", Ct);
        Assert.Equal([kept.Id], (await ReadJsonAsync<List<QuoteResponse>>(list)).Select(quote => quote.Id));

        using var second = await Client.DeleteAsync($"/api/quotes/{deleted.Id}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var row = await db.Quotes.IgnoreQueryFilters().SingleAsync(quote => quote.Id == deleted.Id, Ct);
        Assert.True(row.IsDeleted);
        Assert.Equal("Deleted", row.Text);
        Assert.Equal(2, await db.Quotes.IgnoreQueryFilters().CountAsync(Ct));
    }

    [Fact]
    public async Task Pagination_SkipsDeletedQuotesBeforePaging()
    {
        var first = await CreateQuoteAsync("First");
        var second = await CreateQuoteAsync("Second");
        var third = await CreateQuoteAsync("Third");
        using var delete = await Client.DeleteAsync($"/api/quotes/{second.Id}", Ct);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        using var page1 = await Client.GetAsync("/api/quotes?page=1&size=2", Ct);
        using var page2 = await Client.GetAsync("/api/quotes?page=2&size=2", Ct);

        Assert.Equal([first.Id, third.Id], (await ReadJsonAsync<List<QuoteResponse>>(page1)).Select(quote => quote.Id));
        Assert.Empty(await ReadJsonAsync<List<QuoteResponse>>(page2));
    }

    [Fact]
    public async Task AddDeletedQuoteToCollection_ReturnsNotFoundAndAddsNothing()
    {
        var quote = await CreateQuoteAsync("Deleted");
        using var delete = await Client.DeleteAsync($"/api/quotes/{quote.Id}", Ct);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        using var created = await Client.PostAsJsonAsync(
            "/api/collections", new CreateCollectionRequest("Favorite quotes"), Ct);
        var collection = await ReadJsonAsync<CollectionResponse>(created);

        using var response = await Client.PostAsJsonAsync(
            $"/api/collections/{collection.Id}/items", new AddCollectionItemRequest(quote.Id), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var lookup = await Client.GetAsync($"/api/collections/{collection.Id}", Ct);
        Assert.Empty((await ReadJsonAsync<CollectionResponse>(lookup)).Items);
    }

    [Fact]
    public async Task Repository_InTheSameScope_DoesNotReturnTheQuoteItJustDeleted()
    {
        var quote = await CreateQuoteAsync("Deleted");
        await using var scope = _factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IQuoteRepository>();

        Assert.True(await repository.DeleteAsync(quote.Id, Ct));

        // The deleted entity is still tracked by this DbContext, but the
        // query filter runs in SQL, so it is not returned again.
        Assert.Null(await repository.GetByIdAsync(quote.Id, Ct));
        Assert.Empty(await repository.GetAllAsync(1, 10, Ct));
        Assert.False(await repository.DeleteAsync(quote.Id, Ct));
    }

    private async Task<QuoteResponse> CreateQuoteAsync(string text)
    {
        using var response = await Client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", text), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadJsonAsync<QuoteResponse>(response);
    }

    private async Task AssertNoQuotesSavedAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        Assert.Equal(0, await db.Quotes.IgnoreQueryFilters().CountAsync(Ct));
    }

    private static async Task<HttpValidationProblemDetails> AssertValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await ReadJsonAsync<HttpValidationProblemDetails>(response);
    }

    private static async Task<JsonDocument> ReadJsonDocumentAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

    private static string[] PropertyNames(JsonElement element) =>
        element.EnumerateObject().Select(property => property.Name).ToArray();

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response) =>
        Assert.IsType<T>(await response.Content.ReadFromJsonAsync<T>(Ct));

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        await _factory.DisposeAsync();
    }
}
