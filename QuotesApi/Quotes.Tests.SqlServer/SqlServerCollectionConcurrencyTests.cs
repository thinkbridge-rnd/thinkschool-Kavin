using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.SqlServer;

// Two requests that change the same collection at the same moment. SaveGate holds both
// until each has reached SaveChanges, so they meet in SQL Server: row locks, the Version
// concurrency token and the CollectionItems primary key decide, not timing luck.
public sealed class SqlServerCollectionConcurrencyTests(SqlServerContainerFixture sqlServer) : IAsyncDisposable
{
    private readonly SqlServerApiFactory _factory = new(sqlServer);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AddItem_SameQuoteConcurrently_OneSucceedsOneConflictsAndOneItemIsSaved()
    {
        // Arrange
        using var client = await _factory.CreateAuthenticatedClientAsync("ada@example.test", Ct);
        var collectionId = await CreateCollectionAsync(client);
        var quoteId = await CreateQuoteAsync(client, "Added twice at once.");
        _factory.SaveGate.Arm();

        // Act
        var responses = await Task.WhenAll(AddItemAsync(client, collectionId, quoteId), AddItemAsync(client, collectionId, quoteId));

        // Assert: 409 for the loser (a duplicate-key or version conflict), never 500
        responses.Select(response => response.StatusCode).Should()
            .BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict]);
        responses.Single(response => response.StatusCode == HttpStatusCode.Conflict)
            .Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        (await LoadItemQuoteIdsAsync(collectionId)).Should().Equal(quoteId);
        DisposeAll(responses);
    }

    [Fact]
    public async Task AddItem_TwoQuotesConcurrentlyIntoTheLastFreeSlot_OnlyOneIsSavedAndTheLimitHolds()
    {
        // Arrange: 49 of 50 slots used, two requests for the last one
        using var client = await _factory.CreateAuthenticatedClientAsync("ada@example.test", Ct);
        var collectionId = await CreateCollectionAsync(client);
        var quoteIds = new List<int>();
        for (var number = 1; number <= 51; number++)
            quoteIds.Add(await CreateQuoteAsync(client, $"Quote {number}"));
        foreach (var quoteId in quoteIds.Take(49))
        {
            using var added = await AddItemAsync(client, collectionId, quoteId);
            added.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        _factory.SaveGate.Arm();

        // Act
        var responses = await Task.WhenAll(
            AddItemAsync(client, collectionId, quoteIds[49]),
            AddItemAsync(client, collectionId, quoteIds[50]));

        // Assert
        responses.Select(response => response.StatusCode).Should()
            .BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict]);
        var saved = await LoadItemQuoteIdsAsync(collectionId);
        saved.Should().HaveCount(50);
        var winner = responses[0].StatusCode == HttpStatusCode.OK ? quoteIds[49] : quoteIds[50];
        saved.Should().Contain(winner).And.NotContain(winner == quoteIds[49] ? quoteIds[50] : quoteIds[49]);
        DisposeAll(responses);
    }

    private static async Task<int> CreateCollectionAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/collections", new CreateCollectionRequest("Favourites"), Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<CollectionResponse>(Ct))!.Id;
    }

    private static async Task<int> CreateQuoteAsync(HttpClient client, string text)
    {
        using var response = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", text), Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct))!.Id;
    }

    private static Task<HttpResponseMessage> AddItemAsync(HttpClient client, int collectionId, int quoteId) =>
        client.PostAsJsonAsync($"/api/collections/{collectionId}/items", new AddCollectionItemRequest(quoteId), Ct);

    private Task<List<int>> LoadItemQuoteIdsAsync(int collectionId) =>
        _factory.WithDbContextAsync(db => db.Collections
            .Where(collection => collection.Id == collectionId)
            .SelectMany(collection => collection.Items.Select(item => item.QuoteId))
            .ToListAsync(Ct));

    private static void DisposeAll(IEnumerable<HttpResponseMessage> responses)
    {
        foreach (var response in responses)
            response.Dispose();
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();
}
