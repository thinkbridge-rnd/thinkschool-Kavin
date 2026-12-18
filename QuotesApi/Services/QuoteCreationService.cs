using QuotesApi.Models;
using QuotesApi.Repositories;

namespace QuotesApi.Services;

// The quote-creation workflow: build the quote through the domain factory, then save it.
// The endpoint keeps the HTTP concerns (owner from claims, status codes). Every rule about
// what a valid quote is stays in Quote.Create, so it is never repeated here.
public sealed class QuoteCreationService
{
    private readonly IQuoteRepository _quotes;

    public QuoteCreationService(IQuoteRepository quotes)
    {
        _quotes = quotes;
    }

    // A failed result means nothing was written. ownerId must come from validated claims.
    public async Task<Result<Quote>> CreateAsync(
        CreateQuoteRequest request, string ownerId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        var result = Quote.Create(request.Author, request.Text, ownerId);
        if (!result.IsSuccess)
            return result;

        await _quotes.CreateAsync(result.Value, ct);
        return result;
    }
}
