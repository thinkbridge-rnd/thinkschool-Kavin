using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Services;

namespace QuotesApi.Messaging;

public enum ProcessingOutcome
{
    Processed,
    Duplicate
}

// Saves the deduplication marker and the business effect in one transaction: both or neither.
// Any exception means "not processed"; the caller must not complete the message.
public sealed class IdempotentMessageProcessor(
    QuoteDbContext db, IClock clock, ILogger<IdempotentMessageProcessor> logger)
{
    public async Task<ProcessingOutcome> ProcessAsync(
        IQuoteEventHandler handler, string messageId, BinaryData body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(messageId) || messageId.Length > ProcessedMessage.MaxMessageIdLength)
            throw new InvalidEventException("The message has no usable MessageId.");

        var quoteEvent = QuoteEventSerializer.Deserialize(body);

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            if (await IsProcessedAsync(handler.ConsumerName, messageId, ct))
                return Duplicate(handler.ConsumerName, messageId);

            // The marker is written first: a concurrent delivery of the same message now
            // fails on the primary key before it can repeat the effect.
            db.ProcessedMessages.Add(new ProcessedMessage
            {
                ConsumerName = handler.ConsumerName,
                MessageId = messageId,
                ProcessedAt = clock.UtcNow.UtcDateTime
            });
            await db.SaveChangesAsync(ct);

            await handler.HandleAsync(quoteEvent, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return ProcessingOutcome.Processed;
        }
        catch (DbUpdateException)
        {
            // Rolled back by now. It is a duplicate only if another delivery really committed
            // the marker; this needs no provider-specific error codes. Anything else is a
            // genuine failure and is rethrown so the message is retried.
            db.ChangeTracker.Clear();
            if (await IsProcessedAsync(handler.ConsumerName, messageId, ct))
                return Duplicate(handler.ConsumerName, messageId);
            throw;
        }
    }

    private Task<bool> IsProcessedAsync(string consumer, string messageId, CancellationToken ct) =>
        db.ProcessedMessages.AsNoTracking()
            .AnyAsync(p => p.ConsumerName == consumer && p.MessageId == messageId, ct);

    private ProcessingOutcome Duplicate(string consumer, string messageId)
    {
        logger.LogInformation("Skipped duplicate message {MessageId} for {Consumer}", messageId, consumer);
        return ProcessingOutcome.Duplicate;
    }
}
