using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Services;

namespace QuotesApi.Messaging.Outbox;

// One relay pass: claim pending rows, publish each, then mark it sent.
//
// Delivery is at-least-once. The unsafe window is a crash after the broker accepted the
// message and before ProcessedAt is saved: the row is published again once its lease
// expires, with the same MessageId, and the consumers' idempotency absorbs the duplicate.
// The opposite order (mark first, publish second) could lose a message, so it is never used.
public sealed class OutboxProcessor(
    QuoteDbContext db,
    IQuoteEventPublisher publisher,
    IClock clock,
    IOptions<OutboxOptions> options,
    ILogger<OutboxProcessor> logger)
{
    private readonly OutboxOptions _options = options.Value;

    // Returns how many rows were published and marked sent.
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var now = clock.UtcNow.UtcDateTime;

        var candidates = await db.OutboxMessages.AsNoTracking()
            .Where(m => m.ProcessedAt == null
                        && m.Attempts < _options.MaxAttempts
                        && (m.LockedUntil == null || m.LockedUntil < now))
            .OrderBy(m => m.OccurredAt)
            .Take(_options.BatchSize)
            .ToListAsync(ct);

        var sent = 0;
        foreach (var message in candidates)
        {
            if (await TryClaimAsync(message.Id, ct) && await PublishAsync(message, ct))
                sent++;
        }

        return sent;
    }

    // One conditional UPDATE: it succeeds for exactly one relay, on any provider, because the
    // database re-checks the WHERE clause when it updates the row.
    private async Task<bool> TryClaimAsync(Guid id, CancellationToken ct)
    {
        var now = clock.UtcNow.UtcDateTime;
        var leaseEnd = now + _options.LeaseDuration;

        var claimed = await db.OutboxMessages
            .Where(m => m.Id == id && m.ProcessedAt == null && (m.LockedUntil == null || m.LockedUntil < now))
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.LockedUntil, leaseEnd), ct);

        return claimed == 1;
    }

    private async Task<bool> PublishAsync(OutboxMessage message, CancellationToken ct)
    {
        try
        {
            var quoteEvent = QuoteEventSerializer.Deserialize(BinaryData.FromString(message.Payload));

            // Linked to the host token and bounded: a hung broker must not block the relay.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_options.PublishTimeout);
            await publisher.PublishAsync(quoteEvent, timeout.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown, not a failure. The lease expires and the row is retried later.
            throw;
        }
        catch (Exception ex)
        {
            await RecordFailureAsync(message, ex);
            return false;
        }

        await MarkSentAsync(message.Id);
        return true;
    }

    // CancellationToken.None: the broker already has the message, so an interrupted marker
    // write would only cause a needless duplicate.
    private async Task MarkSentAsync(Guid id)
    {
        var processedAt = clock.UtcNow.UtcDateTime;
        await db.OutboxMessages.Where(m => m.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.ProcessedAt, processedAt)
                .SetProperty(m => m.LockedUntil, (DateTime?)null)
                .SetProperty(m => m.LastError, (string?)null), CancellationToken.None);
        logger.LogInformation("Outbox message {OutboxId} published", id);
    }

    private async Task RecordFailureAsync(OutboxMessage message, Exception ex)
    {
        var attempts = message.Attempts + 1;
        var retryAt = clock.UtcNow.UtcDateTime + _options.RetryDelay * attempts;
        var error = ex.GetType().Name;

        await db.OutboxMessages.Where(m => m.Id == message.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.Attempts, attempts)
                .SetProperty(m => m.LastError, error)
                .SetProperty(m => m.LockedUntil, (DateTime?)retryAt), CancellationToken.None);

        if (attempts >= _options.MaxAttempts)
            logger.LogError(ex, "Outbox message {OutboxId} failed {Attempts} times and will not be retried", message.Id, attempts);
        else
            logger.LogWarning(ex, "Outbox message {OutboxId} failed (attempt {Attempts}); will retry", message.Id, attempts);
    }
}
