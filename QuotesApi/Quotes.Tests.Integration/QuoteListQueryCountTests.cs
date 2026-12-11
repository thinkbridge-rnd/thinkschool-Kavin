using System.Net;
using System.Net.Http.Json;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.Integration;

// Regression guard for the Day 5 piece 1 finding: GET /api/quotes must read a page with ONE
// database command, however many quotes the page holds. The count is exact and
// deterministic, so no wall-clock threshold is involved.
public sealed class QuoteListQueryCountTests : IAsyncLifetime
{
    private const int SeededQuotes = 12;
    private readonly QuotesApiFactory _factory = new();
    private HttpClient? _client;

    private HttpClient Client => _client ?? throw new InvalidOperationException("InitializeAsync has not run.");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _client = await _factory.CreateAuthenticatedClientAsync(Ct);

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    public async Task GetQuotes_AnyPageSize_UsesExactlyOneDatabaseCommand(int size)
    {
        // Arrange: 12 quotes, one of them soft-deleted, so the filter is part of the query.
        var ids = await SeedQuotesAsync();
        using var delete = await Client.DeleteAsync($"/api/quotes/{ids[2]}", Ct);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        _factory.DatabaseCommands.Reset();

        // Act
        using var response = await Client.GetAsync($"/api/quotes?page=1&size={size}", Ct);

        // Assert: 200, one command, and that one command is the quote page query.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, _factory.DatabaseCommands.Count);
        var command = Assert.Single(_factory.DatabaseCommands.Commands);
        Assert.Contains("\"Quotes\"", command);
        Assert.Contains("IsDeleted", command);
        Assert.Contains("LIMIT", command);
    }

    [Fact]
    public async Task GetQuotes_SecondPage_KeepsOrderPaginationAndSoftDeleteFilterWithOneCommand()
    {
        // Arrange
        var ids = await SeedQuotesAsync();
        using var delete = await Client.DeleteAsync($"/api/quotes/{ids[2]}", Ct);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        _factory.DatabaseCommands.Reset();

        // Act: page 2 of size 5 over the 11 visible quotes.
        using var response = await Client.GetAsync("/api/quotes?page=2&size=5", Ct);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct);
        var visible = ids.Where(id => id != ids[2]).ToList();
        Assert.Equal(visible.Skip(5).Take(5), page!.Select(q => q.Id));
        Assert.Equal(1, _factory.DatabaseCommands.Count);
    }

    private async Task<List<int>> SeedQuotesAsync()
    {
        var ids = new List<int>();
        for (var n = 1; n <= SeededQuotes; n++)
        {
            using var response = await Client.PostAsJsonAsync(
                "/api/quotes", new CreateQuoteRequest($"Author {n:00}", $"Synthetic quote {n:00}."), Ct);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            ids.Add((await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct))!.Id);
        }

        return ids;
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _factory.Dispose();
        return ValueTask.CompletedTask;
    }
}
