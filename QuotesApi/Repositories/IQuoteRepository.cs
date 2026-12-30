using QuotesApi.Messaging;
using QuotesApi.Models;

namespace QuotesApi.Repositories;

public interface IQuoteRepository
{
    Task<List<Quote>> GetAllAsync(
        int page, int size, CancellationToken ct);

    Task<Quote?> GetByIdAsync(
        int id, CancellationToken ct);

    // Saves the quote and the event describing it in one transaction (transactional outbox).
    // The event is built after the first save because the database generates the quote's Id.
    // A null buildEvent saves the quote alone (outbox off).
    Task<Quote> CreateAsync(
        Quote quote, Func<Quote, QuoteCreatedEvent>? buildEvent, CancellationToken ct);

    Task<bool> DeleteAsync(
        int id, CancellationToken ct);
}