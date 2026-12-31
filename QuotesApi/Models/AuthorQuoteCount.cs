namespace QuotesApi.Models;

// How many quote-created events have been counted per author.
public sealed class AuthorQuoteCount
{
    public required string Author { get; init; }
    public int Count { get; set; }
}
