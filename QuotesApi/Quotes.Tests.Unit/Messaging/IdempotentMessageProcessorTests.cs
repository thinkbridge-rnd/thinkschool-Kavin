using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using QuotesApi.Data;
using QuotesApi.Messaging;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.Messaging;

public sealed class IdempotentMessageProcessorTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public IdempotentMessageProcessorTests()
    {
        _connection.Open();
        using var db = NewContext();
        db.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QuoteDbContext NewContext() =>
        new(new DbContextOptionsBuilder<QuoteDbContext>().UseSqlite(_connection).Options);

    private static QuoteCreatedEvent NewEvent(string author = "Ada") =>
        new(Guid.NewGuid(), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), 1, "owner-1", author);

    // A new context per call, like the new DI scope each received message gets.
    private async Task<ProcessingOutcome> ProcessAsync(
        Func<QuoteDbContext, IQuoteEventHandler> handler, string messageId, BinaryData body)
    {
        await using var db = NewContext();
        var processor = new IdempotentMessageProcessor(
            db, new SystemClock(), NullLogger<IdempotentMessageProcessor>.Instance);
        return await processor.ProcessAsync(handler(db), messageId, body, Ct);
    }

    private static IQuoteEventHandler Audit(QuoteDbContext db) => new AuditLogHandler(db, new SystemClock());
    private static IQuoteEventHandler Notify(QuoteDbContext db) => new AuthorQuoteCountHandler(db);

    [Fact]
    public async Task ProcessAsync_SameMessageTwice_AppliesTheEffectOnce()
    {
        var body = QuoteEventSerializer.Serialize(NewEvent());

        (await ProcessAsync(Notify, "m1", body)).Should().Be(ProcessingOutcome.Processed);
        (await ProcessAsync(Notify, "m1", body)).Should().Be(ProcessingOutcome.Duplicate);

        await using var db = NewContext();
        (await db.AuthorQuoteCounts.SingleAsync(Ct)).Count.Should().Be(1);
    }

    [Fact]
    public async Task ProcessAsync_SameMessageForBothConsumers_EachProcessesIt()
    {
        var body = QuoteEventSerializer.Serialize(NewEvent());

        (await ProcessAsync(Audit, "m1", body)).Should().Be(ProcessingOutcome.Processed);
        (await ProcessAsync(Notify, "m1", body)).Should().Be(ProcessingOutcome.Processed);

        await using var db = NewContext();
        (await db.AuditLogEntries.CountAsync(Ct)).Should().Be(1);
        (await db.AuthorQuoteCounts.SingleAsync(Ct)).Count.Should().Be(1);
    }

    [Fact]
    public async Task ProcessAsync_TwoEventsForOneAuthor_CountsBoth()
    {
        await ProcessAsync(Notify, "m1", QuoteEventSerializer.Serialize(NewEvent()));
        await ProcessAsync(Notify, "m2", QuoteEventSerializer.Serialize(NewEvent()));

        await using var db = NewContext();
        (await db.AuthorQuoteCounts.SingleAsync(Ct)).Count.Should().Be(2);
    }

    [Fact]
    public async Task ProcessAsync_HandlerFails_RollsBackSoRedeliveryProcessesIt()
    {
        var body = QuoteEventSerializer.Serialize(NewEvent());

        var failing = () => ProcessAsync(db => new FailsAfterEffect(Notify(db)), "m1", body);
        await failing.Should().ThrowAsync<InvalidOperationException>();

        await using (var db = NewContext())
        {
            (await db.ProcessedMessages.AnyAsync(Ct)).Should().BeFalse();
            (await db.AuthorQuoteCounts.AnyAsync(Ct)).Should().BeFalse();
        }

        (await ProcessAsync(Notify, "m1", body)).Should().Be(ProcessingOutcome.Processed);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("null")]
    public async Task ProcessAsync_PoisonBody_ThrowsAndRecordsNothing(string body)
    {
        var act = () => ProcessAsync(Audit, "m1", BinaryData.FromString(body));

        await act.Should().ThrowAsync<InvalidEventException>();
        await using var db = NewContext();
        (await db.ProcessedMessages.AnyAsync(Ct)).Should().BeFalse();
    }

    // Fails after the real handler ran, so rollback of the effect itself is proven.
    private sealed class FailsAfterEffect(IQuoteEventHandler inner) : IQuoteEventHandler
    {
        public string ConsumerName => inner.ConsumerName;

        public async Task HandleAsync(QuoteCreatedEvent quoteEvent, CancellationToken ct)
        {
            await inner.HandleAsync(quoteEvent, ct);
            throw new InvalidOperationException("boom");
        }
    }
}
