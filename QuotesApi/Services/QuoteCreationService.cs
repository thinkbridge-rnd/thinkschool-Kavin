using QuotesApi.Messaging;
using QuotesApi.Models;
using QuotesApi.Repositories;

namespace QuotesApi.Services;

// The quote-creation workflow: build the quote through the domain factory, then save it.
// The endpoint keeps the HTTP concerns (owner from claims, status codes). Every rule about
// what a valid quote is stays in Quote.Create, so it is never repeated here.
public sealed class QuoteCreationService
{
    public static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(5);

    private readonly IQuoteRepository _quotes;
    private readonly IQuoteEventPublisher _publisher;
    private readonly IClock _clock;
    private readonly ILogger<QuoteCreationService> _logger;

    public QuoteCreationService(
        IQuoteRepository quotes,
        IQuoteEventPublisher publisher,
        IClock clock,
        ILogger<QuoteCreationService> logger)
    {
        _quotes = quotes;
        _publisher = publisher;
        _clock = clock;
        _logger = logger;
    }

    // A failed result means nothing was written. ownerId must come from validated claims.
    public async Task<Result<Quote>> CreateAsync(
        CreateQuoteRequest request, string ownerId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        var result = Quote.Create(request.Author, request.Text, ownerId);
        if (!result.IsSuccess)
            return result;

        // Outside the publish try/catch: a failed save propagates and nothing is published.
        await _quotes.CreateAsync(result.Value, ct);
        await PublishCreatedAsync(result.Value);
        return result;
    }

    // The quote is already saved, so a publishing failure is logged, not returned: an error
    // response would invite a retry and a second copy. The event is then lost (no Outbox).
    private async Task PublishCreatedAsync(Quote quote)
    {
        var quoteEvent = new QuoteCreatedEvent(
            Guid.NewGuid(), _clock.UtcNow.UtcDateTime, quote.Id, quote.OwnerId, quote.Author);

        // Not the request token: a client disconnect must not cancel the publish.
        using var timeout = new CancellationTokenSource(PublishTimeout);
        try
        {
            await _publisher.PublishAsync(quoteEvent, timeout.Token);
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "Publishing timed out after {TimeoutSeconds}s; event lost for quote {QuoteId}, event {EventId}",
                PublishTimeout.TotalSeconds, quote.Id, quoteEvent.EventId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Publishing failed; event lost for quote {QuoteId}, event {EventId}",
                quote.Id, quoteEvent.EventId);
        }
    }
}
