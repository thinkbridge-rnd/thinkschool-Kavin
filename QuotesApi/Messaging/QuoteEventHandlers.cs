using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Services;

namespace QuotesApi.Messaging;

// A handler only stages or runs its business effect. The processor owns the transaction.
public interface IQuoteEventHandler
{
    // Part of the deduplication key, so it must never change once messages are processed.
    string ConsumerName { get; }

    Task HandleAsync(QuoteCreatedEvent quoteEvent, CancellationToken ct);
}

// "audit" subscription: one audit row per event.
public sealed class AuditLogHandler(QuoteDbContext db, IClock clock) : IQuoteEventHandler
{
    public const string Name = "audit";

    public string ConsumerName => Name;

    public Task HandleAsync(QuoteCreatedEvent quoteEvent, CancellationToken ct)
    {
        db.AuditLogEntries.Add(new AuditLogEntry
        {
            EventId = quoteEvent.EventId,
            QuoteId = quoteEvent.QuoteId,
            OwnerId = quoteEvent.OwnerId,
            Author = quoteEvent.Author,
            OccurredAt = quoteEvent.OccurredAt,
            RecordedAt = clock.UtcNow.UtcDateTime
        });
        return Task.CompletedTask;
    }
}

// "notify" subscription: keeps the per-author quote count.
public sealed class AuthorQuoteCountHandler(QuoteDbContext db) : IQuoteEventHandler
{
    public const string Name = "notify";

    public string ConsumerName => Name;

    public async Task HandleAsync(QuoteCreatedEvent quoteEvent, CancellationToken ct)
    {
        // Count = Count + 1 runs in the database, so competing consumers cannot lose an update.
        var updated = await db.AuthorQuoteCounts
            .Where(a => a.Author == quoteEvent.Author)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.Count, a => a.Count + 1), ct);

        // First quote of this author. If two consumers insert at once, one fails on the
        // primary key, rolls back and succeeds on redelivery.
        if (updated == 0)
            db.AuthorQuoteCounts.Add(new AuthorQuoteCount { Author = quoteEvent.Author, Count = 1 });
    }
}
