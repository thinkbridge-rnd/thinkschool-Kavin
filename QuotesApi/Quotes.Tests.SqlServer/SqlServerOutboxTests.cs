using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuotesApi.Data;
using QuotesApi.Messaging;
using QuotesApi.Messaging.Outbox;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.SqlServer;

// Day 20 on real SQL Server 2022: a parked outbox row (LockedUntil = DateTime.MaxValue, which must
// fit datetime2) is skipped by the relay, and clearing LockedUntil makes it eligible again. The
// SQL statements are the ones documented in Day20/piece1/README.md.
public sealed class SqlServerOutboxTests(SqlServerContainerFixture sqlServer) : IAsyncDisposable
{
    private readonly SqlServerApiFactory _factory = new(sqlServer);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ParkedRow_IsSkippedByTheRelayAndEligibleAgainOnceLockedUntilIsCleared()
    {
        var publisher = new CountingPublisher();
        var eventId = await _factory.WithDbContextAsync(SeedParkedRowAsync);

        // Parked: the documented query finds it, and a relay pass publishes nothing.
        var parkedCount = await _factory.WithDbContextAsync(db => db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS Value FROM OutboxMessages " +
            "WHERE ProcessedAt IS NULL AND LockedUntil = '9999-12-31 23:59:59.9999999'").SingleAsync(Ct));
        var skipped = await _factory.WithDbContextAsync(db => RunPassAsync(db, publisher));

        Assert.Equal(1, parkedCount);
        Assert.Equal(new OutboxPassResult(0, BrokerUnavailable: false), skipped);
        Assert.Equal(0, publisher.Calls);

        // The documented recovery statement, with the lowercase id exactly as it appears in a log line.
        var updated = await _factory.WithDbContextAsync(db => db.Database.ExecuteSqlRawAsync(
            "UPDATE OutboxMessages SET LockedUntil = NULL, Attempts = 0 WHERE Id = {0}", eventId.ToString()));
        var recovered = await _factory.WithDbContextAsync(db => RunPassAsync(db, publisher));

        Assert.Equal(1, updated);
        Assert.Equal(new OutboxPassResult(1, BrokerUnavailable: false), recovered);
        Assert.Equal(eventId, Assert.Single(publisher.Published).EventId);
        var row = await _factory.WithDbContextAsync(db => db.OutboxMessages.AsNoTracking().SingleAsync(Ct));
        Assert.NotNull(row.ProcessedAt);
    }

    private async Task<Guid> SeedParkedRowAsync(QuoteDbContext db)
    {
        var quote = Quote.Create("Ada", "Parked.", "internal:1").Value;
        db.Quotes.Add(quote);
        await db.SaveChangesAsync(Ct);

        var quoteEvent = new QuoteCreatedEvent(
            Guid.NewGuid(), _factory.Clock.UtcNow.UtcDateTime, quote.Id, "internal:1", quote.Author);
        var row = OutboxMessage.For(quoteEvent);
        row.LockedUntil = OutboxMessage.ParkedUntil;
        db.OutboxMessages.Add(row);
        await db.SaveChangesAsync(Ct);
        return row.Id;
    }

    private Task<OutboxPassResult> RunPassAsync(QuoteDbContext db, IQuoteEventPublisher publisher) =>
        new OutboxProcessor(db, publisher, _factory.Clock, Options.Create(new OutboxOptions()),
            NullLogger<OutboxProcessor>.Instance).RunOnceAsync(Ct);

    private sealed class CountingPublisher : IQuoteEventPublisher
    {
        public List<QuoteCreatedEvent> Published { get; } = [];
        public int Calls => Published.Count;

        public Task PublishAsync(QuoteCreatedEvent quoteEvent, CancellationToken ct)
        {
            Published.Add(quoteEvent);
            return Task.CompletedTask;
        }
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();
}
