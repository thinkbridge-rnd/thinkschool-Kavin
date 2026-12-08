namespace QuotesApi.Models;

public sealed record CollectionItem
{
    public int QuoteId { get; }
    public DateTimeOffset AddedAt { get; }

    public CollectionItem(int quoteId, DateTimeOffset addedAt)
    {
        QuoteId = quoteId;
        AddedAt = addedAt;
    }
}
