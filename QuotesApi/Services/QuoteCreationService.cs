using QuotesApi.Messaging;
using QuotesApi.Messaging.Outbox;
using QuotesApi.Models;
using QuotesApi.Repositories;

namespace QuotesApi.Services;

// The quote-creation workflow: build the quote through the domain factory, then save it.
// The endpoint keeps the HTTP concerns (owner from claims, status codes). Every rule about
// what a valid quote is stays in Quote.Create, so it is never repeated here.
//
// The QuoteCreated event is not published here. When messaging is enabled it is saved as an
// outbox row in the same transaction as the quote, and OutboxRelay publishes it later, so a broker outage or a
// crash can no longer lose the event or make the database and the queue disagree.
public sealed class QuoteCreationService
{
    private readonly IQuoteRepository _quotes;
    private readonly IClock _clock;
    private readonly OutboxWriteSetting _outbox;

    public QuoteCreationService(IQuoteRepository quotes, IClock clock, OutboxWriteSetting outbox)
    {
        _quotes = quotes;
        _clock = clock;
        _outbox = outbox;
    }

    // A failed result means nothing was written. ownerId must come from validated claims.
    public async Task<Result<Quote>> CreateAsync(
        CreateQuoteRequest request, string ownerId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        var result = Quote.Create(request.Author, request.Text, ownerId);
        if (!result.IsSuccess)
            return result;

        await _quotes.CreateAsync(result.Value, _outbox.Enabled ? BuildEvent : null, ct);
        return result;
    }

    private QuoteCreatedEvent BuildEvent(Quote quote) => new(
        Guid.NewGuid(), _clock.UtcNow.UtcDateTime, quote.Id, quote.OwnerId!, quote.Author);
}
