using QuotesApi.Caching;
using QuotesApi.Messaging;
using QuotesApi.Models;

namespace QuotesApi.Repositories;

// Drops every cached quote list after a write has been committed. A decorator, so
// QuoteRepository and its transaction (quote + outbox row) are untouched, and every caller
// of the repository is covered. Reads pass straight through: GetByIdAsync feeds the delete
// endpoint's existence and ownership checks, so it must never see a cached value.
public sealed class InvalidatingQuoteRepository(
    IQuoteRepository inner,
    QuoteListCache cache,
    ILogger<InvalidatingQuoteRepository> logger) : IQuoteRepository
{
    public Task<List<Quote>> GetAllAsync(int page, int size, CancellationToken ct) =>
        inner.GetAllAsync(page, size, ct);

    public Task<Quote?> GetByIdAsync(int id, CancellationToken ct) =>
        inner.GetByIdAsync(id, ct);

    public async Task<Quote> CreateAsync(Quote quote, Func<Quote, QuoteCreatedEvent>? buildEvent, CancellationToken ct)
    {
        var created = await inner.CreateAsync(quote, buildEvent, ct);
        await InvalidateAsync();
        return created;
    }

    public async Task<bool> DeleteAsync(int id, CancellationToken ct)
    {
        var deleted = await inner.DeleteAsync(id, ct);
        if (deleted)
            await InvalidateAsync();
        return deleted;
    }

    // The write is already committed, so a cache failure must not turn it into an error
    // response (the client would retry a write that worked). InvalidateAllAsync is bounded and
    // logs its own failures; this catch only covers an unexpected exception from it.
    private async Task InvalidateAsync()
    {
        try
        {
            await cache.InvalidateAllAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "Quote list cache invalidation failed unexpectedly after a committed write; stale pages can be served until they expire.");
        }
    }
}
