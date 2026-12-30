using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Services;

namespace QuotesApi.Messaging.Outbox;

// BrokerUnavailable: the pass stopped early because a publish failed for a reason that
// retrying later can fix.
public readonly record struct OutboxPassResult(int Sent, bool BrokerUnavailable);

// One relay pass: claim pending rows, publish each, then mark it sent.
//
// Delivery is at-least-once. The unsafe window is a crash after the broker accepted the
// message and before ProcessedAt is saved: the row is published again once its lease
// expires, with the same MessageId, and the consumers' idempotency absorbs the duplicate.
// The opposite order (mark first, publish second) could lose a message, so it is never used.
//
// Failures:
//   - Transient (broker down, timeout, ...): the row backs off (capped, doubling) and is retried
//     for as long as it takes, and the pass STOPS: if the broker is down, trying the rest of
//     the batch would only repeat the failure. Rows are claimed one at a time, so the rest of
//     the batch was never claimed and its attempt counts are untouched.
//   - Permanent (unreadable payload, message too large): the row is parked (see
//     OutboxMessage.ParkedUntil) and the pass carries on with the next row.
public sealed class OutboxProcessor(
    QuoteDbContext db,
    IQuoteEventPublisher publisher,
    IClock clock,
    IOptions<OutboxOptions> options,
    ILogger<OutboxProcessor> logger)
{
    // Consecutive failures of one row before its log level rises from Warning to Error.
    private const int ErrorLogAfterAttempts = 10;

    private readonly OutboxOptions _options = options.Value;

    public async Task<OutboxPassResult> RunOnceAsync(CancellationToken ct)
    {
        var now = clock.UtcNow.UtcDateTime;

        var candidates = await db.OutboxMessages.AsNoTracking()
            .Where(m => m.ProcessedAt == null
                        && (m.LockedUntil == null || m.LockedUntil < now))
            .OrderBy(m => m.OccurredAt)
            .Take(_options.BatchSize)
            .ToListAsync(ct);

        var sent = 0;
        foreach (var message in candidates)
        {
            if (!await TryClaimAsync(message.Id, ct))
                continue;

            switch (await PublishAsync(message, ct))
            {
                case PublishOutcome.Sent:
                    sent++;
                    break;
                case PublishOutcome.BrokerUnavailable:
                    return new OutboxPassResult(sent, BrokerUnavailable: true);
            }
        }

        return new OutboxPassResult(sent, BrokerUnavailable: false);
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

    private enum PublishOutcome { Sent, Parked, BrokerUnavailable }

    private async Task<PublishOutcome> PublishAsync(OutboxMessage message, CancellationToken ct)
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
            return await RecordFailureAsync(message, ex);
        }

        await MarkSentAsync(message.Id);
        return PublishOutcome.Sent;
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

    // The increment is done by the database (Attempts = Attempts + 1), not from the snapshot
    // read at the start of the pass, and only while the row is still unsent.
    private async Task<PublishOutcome> RecordFailureAsync(OutboxMessage message, Exception ex)
    {
        var permanent = OutboxFailurePolicy.Classify(ex) == OutboxFailureKind.Permanent;
        var attempt = message.Attempts + 1;
        var lockedUntil = permanent
            ? OutboxMessage.ParkedUntil
            : clock.UtcNow.UtcDateTime + OutboxFailurePolicy.Backoff(attempt, _options);
        var error = ex.GetType().Name;

        await db.OutboxMessages.Where(m => m.Id == message.Id && m.ProcessedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.Attempts, m => m.Attempts + 1)
                .SetProperty(m => m.LastError, error)
                .SetProperty(m => m.LockedUntil, (DateTime?)lockedUntil), CancellationToken.None);

        if (permanent)
        {
            logger.LogError(ex,
                "Outbox message {OutboxId} can never be published and is parked. Fix the cause, then set LockedUntil to NULL to retry it",
                message.Id);
            return PublishOutcome.Parked;
        }

        // A message still failing after many attempts is an outage someone should look at.
        var level = attempt >= ErrorLogAfterAttempts ? LogLevel.Error : LogLevel.Warning;
        logger.Log(level, ex, "Outbox message {OutboxId} failed (attempt {Attempt}); retrying with backoff", message.Id, attempt);
        return PublishOutcome.BrokerUnavailable;
    }
}
