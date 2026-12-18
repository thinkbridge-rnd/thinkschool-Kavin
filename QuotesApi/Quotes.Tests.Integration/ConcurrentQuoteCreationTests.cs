using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Models;
using QuotesApi.Repositories;
using Xunit;

namespace Quotes.Tests.Integration;

// Concurrent POST /api/quotes against one host. No timing is asserted: every request must
// finish with 201, get its own ID, and be saved once with the caller as owner.
public sealed class ConcurrentQuoteCreationTests : IAsyncLifetime
{
    private const int ParallelRequests = 10;
    private readonly QuotesApiFactory _factory = QuotesApiFactory.ForCurrentTest();
    private HttpClient? _client;

    private HttpClient Client => _client ?? throw new InvalidOperationException("InitializeAsync has not run.");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _client = await _factory.CreateAuthenticatedClientAsync(Ct);

    [Fact]
    [FileDatabase("Concurrent requests write on separate connections; the result must reflect SQLite's database write lock, as in production, not shared-cache table locking.")]
    public async Task PostQuote_ParallelRequests_AllSucceedWithUniqueIdsAndTheCallerAsOwner()
    {
        // Arrange
        var ownerId = await _factory.TestUserOwnerIdAsync(Ct);

        // Act: the requests are started together and awaited together, so they overlap.
        var requests = Enumerable.Range(1, ParallelRequests)
            .Select(n => Client.PostAsJsonAsync(
                "/api/quotes", new CreateQuoteRequest($"Author {n}", $"Concurrent quote {n}."), Ct))
            .ToList();
        var responses = await Task.WhenAll(requests);

        // Assert: all 201, each with its own ID.
        var created = new List<QuoteResponse>();
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                created.Add(Assert.IsType<QuoteResponse>(await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct)));
            }
        }

        Assert.Equal(ParallelRequests, created.Select(q => q.Id).Distinct().Count());

        // Assert: what was stored matches what each request sent, with the caller as owner.
        await using var scope = _factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IQuoteRepository>();
        foreach (var quote in created)
        {
            var saved = Assert.IsType<Quote>(await repository.GetByIdAsync(quote.Id, Ct));
            Assert.Equal(quote.Author, saved.Author);
            Assert.Equal(quote.Text, saved.Text);
            Assert.Equal(ownerId, saved.OwnerId);
        }

        var all = await repository.GetAllAsync(1, 100, Ct);
        Assert.Equal(ParallelRequests, all.Count);
        Assert.Equal(
            Enumerable.Range(1, ParallelRequests).Select(n => $"Concurrent quote {n}.").Order(),
            all.Select(q => q.Text).Order());
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _factory.Dispose();
        return ValueTask.CompletedTask;
    }
}
