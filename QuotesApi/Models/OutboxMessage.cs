using QuotesApi.Messaging;

namespace QuotesApi.Models;

// One event waiting to be published. It is written in the same transaction as the domain
// change it describes, so the two can never diverge.
public sealed class OutboxMessage
{
    public const int MaxTypeLength = 100;
    public const int MaxErrorLength = 200;

    // The event's EventId, reused as the broker MessageId: every republish of this row
    // carries the same id, which is what the consumers' deduplication relies on.
    public required Guid Id { get; init; }

    // The quote this event is about (foreign key to Quotes).
    public required int QuoteId { get; init; }

    public required string Type { get; init; }
    public required string Payload { get; init; }
    public required DateTime OccurredAt { get; init; }

    // null until a publish succeeded. This single column is the "sent" marker.
    public DateTime? ProcessedAt { get; set; }

    // Lease: while in the future, one relay owns the row. A crashed relay's lease simply
    // expires and the row becomes claimable again.
    public DateTime? LockedUntil { get; set; }

    // LockedUntil value of a parked row: a lease that never expires. The relay's candidate
    // query and its atomic claim both require LockedUntil to be in the past, so a parked row
    // is skipped with no extra condition. To recover one, set LockedUntil to NULL.
    public static readonly DateTime ParkedUntil = DateTime.MaxValue;

    // Failed publishes so far. Drives the backoff only; it is not a retry limit.
    public int Attempts { get; set; }

    // Exception type only, never its message: that text can hold connection details.
    public string? LastError { get; set; }

    public bool IsParked => ProcessedAt is null && LockedUntil == ParkedUntil;

    public static OutboxMessage For(QuoteCreatedEvent quoteEvent) => new()
    {
        Id = quoteEvent.EventId,
        QuoteId = quoteEvent.QuoteId,
        Type = nameof(QuoteCreatedEvent),
        Payload = QuoteEventSerializer.Serialize(quoteEvent).ToString(),
        OccurredAt = quoteEvent.OccurredAt
    };
}
