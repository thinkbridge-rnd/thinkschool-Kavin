namespace QuotesApi.Models;

// The public JSON shape of a quote. IsDeleted is internal state and is not exposed.
public sealed record QuoteResponse(int Id, string Author, string Text)
{
    public static QuoteResponse From(Quote quote) => new(quote.Id, quote.Author, quote.Text);
}
