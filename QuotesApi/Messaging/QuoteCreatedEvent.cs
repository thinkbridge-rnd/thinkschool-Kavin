namespace QuotesApi.Messaging;

// What subscribers learn about a new quote. The quote text is left out on purpose: no
// consumer needs it, and messages can sit in a queue or dead-letter queue for a long time.
public sealed record QuoteCreatedEvent(
    Guid EventId,
    DateTime OccurredAt,
    int QuoteId,
    string OwnerId,
    string Author,
    int SchemaVersion = QuoteCreatedEvent.CurrentSchemaVersion)
{
    public const int CurrentSchemaVersion = 1;
}
