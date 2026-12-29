namespace QuotesApi.Models;

public sealed class AuditLogEntry
{
    public int Id { get; private set; }
    public required Guid EventId { get; init; }
    public required int QuoteId { get; init; }
    public required string OwnerId { get; init; }
    public required string Author { get; init; }
    public required DateTime OccurredAt { get; init; }
    public required DateTime RecordedAt { get; init; }
}
