using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuotesApi.Data;
using QuotesApi.Messaging;
using QuotesApi.Messaging.Outbox;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.Messaging.Outbox;

// Real SQLite, a fake clock and a recording publisher: the transaction and the relay are
// exercised for real, only the broker and time are replaced.
public sealed class OutboxTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly RecordingPublisher _publisher = new();
    private readonly OutboxOptions _options = new();

    public OutboxTests()
    {
        _connection.Open();
        using var db = NewContext();
        db.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QuoteDbContext NewContext()
    {
        var context = new QuoteDbContext(new DbContextOptionsBuilder<QuoteDbContext>().UseSqlite(_connection).Options);
        // SQLite does not enforce foreign keys unless asked; the real app connection does.
        context.Database.ExecuteSqlRaw("PRAGMA foreign_keys = ON;");
        return context;
    }

    // A new context per call, like the new DI scope of every relay pass.
    private Task<int> RelayPassAsync(IQuoteEventPublisher? publisher = null) => RelayPassWithTokenAsync(publisher, Ct);

    private async Task<int> RelayPassWithTokenAsync(IQuoteEventPublisher? publisher, CancellationToken ct)
    {
        await using var db = NewContext();
        var processor = new OutboxProcessor(
            db, publisher ?? _publisher, _clock, Options.Create(_options), NullLogger<OutboxProcessor>.Instance);
        return await processor.RunOnceAsync(ct);
    }

    private async Task<Quote> CreateQuoteAsync(Func<Quote, QuoteCreatedEvent>? buildEvent = null)
    {
        await using var db = NewContext();
        var repository = new QuoteRepository(db, NullLogger<QuoteRepository>.Instance);
        var quote = Quote.Create("Ada", "Text.", "internal:1").Value;
        return await repository.CreateAsync(quote, buildEvent ?? NewEvent, Ct);
    }

    private QuoteCreatedEvent NewEvent(Quote quote) =>
        new(Guid.NewGuid(), _clock.UtcNow.UtcDateTime, quote.Id, quote.OwnerId!, quote.Author);

    private async Task<OutboxMessage> TheOutboxRowAsync()
    {
        await using var db = NewContext();
        return await db.OutboxMessages.AsNoTracking().SingleAsync(Ct);
    }

    // ---- Writing: the quote and its outbox row are atomic -------------------------------

    [Fact]
    public async Task CreateAsync_Success_SavesTheQuoteAndOnePendingOutboxRow()
    {
        var quote = await CreateQuoteAsync();

        var row = await TheOutboxRowAsync();
        row.QuoteId.Should().Be(quote.Id);
        row.ProcessedAt.Should().BeNull();
        QuoteEventSerializer.Deserialize(BinaryData.FromString(row.Payload)).EventId.Should().Be(row.Id);
    }

    [Fact]
    public async Task CreateAsync_EventBuilderThrows_RollsBackTheQuote()
    {
        var act = () => CreateQuoteAsync(_ => throw new InvalidOperationException("boom"));

        await act.Should().ThrowAsync<InvalidOperationException>();
        await using var db = NewContext();
        (await db.Quotes.IgnoreQueryFilters().CountAsync(Ct)).Should().Be(0);
        (await db.OutboxMessages.CountAsync(Ct)).Should().Be(0);
    }

    // The second SaveChanges fails inside the database (duplicate primary key), after the
    // quote was already written: the quote must disappear with it.
    [Fact]
    public async Task CreateAsync_OutboxInsertFails_RollsBackTheQuote()
    {
        var first = await CreateQuoteAsync();
        var existingEventId = (await TheOutboxRowAsync()).Id;

        var act = () => CreateQuoteAsync(q =>
            new QuoteCreatedEvent(existingEventId, _clock.UtcNow.UtcDateTime, q.Id, q.OwnerId!, q.Author));

        await act.Should().ThrowAsync<DbUpdateException>();
        await using var db = NewContext();
        (await db.Quotes.IgnoreQueryFilters().Select(q => q.Id).ToListAsync(Ct)).Should().Equal(first.Id);
        (await db.OutboxMessages.CountAsync(Ct)).Should().Be(1);
    }

    [Fact]
    public async Task OutboxMessage_ForQuoteThatDoesNotExist_IsRejectedByTheForeignKey()
    {
        await using var db = NewContext();
        db.OutboxMessages.Add(OutboxMessage.For(
            new QuoteCreatedEvent(Guid.NewGuid(), _clock.UtcNow.UtcDateTime, 999, "owner", "Ada")));

        var act = () => db.SaveChangesAsync(Ct);

        await act.Should().ThrowAsync<DbUpdateException>();
    }

    // ---- Relaying -------------------------------------------------------------------------

    [Fact]
    public async Task RunOnce_PendingRow_PublishesItWithTheEventIdAndMarksItSent()
    {
        await CreateQuoteAsync();
        var row = await TheOutboxRowAsync();

        var sent = await RelayPassAsync();

        sent.Should().Be(1);
        _publisher.Published.Should().ContainSingle().Which.EventId.Should().Be(row.Id);
        (await TheOutboxRowAsync()).ProcessedAt.Should().Be(_clock.UtcNow.UtcDateTime);
    }

    [Fact]
    public async Task RunOnce_AlreadySent_PublishesNothing()
    {
        await CreateQuoteAsync();
        await RelayPassAsync();

        (await RelayPassAsync()).Should().Be(0);

        _publisher.Published.Should().HaveCount(1);
    }

    // The crash scenario of the assessment, part 1: the broker is down (or the process dies
    // before the publish). The row stays pending, so nothing is lost; a later pass delivers it.
    [Fact]
    public async Task RunOnce_PublishFails_KeepsTheRowPendingAndDeliversItLater()
    {
        await CreateQuoteAsync();
        _publisher.FailWith = new InvalidOperationException("broker down: secret-connection-string");

        (await RelayPassAsync()).Should().Be(0);

        var failed = await TheOutboxRowAsync();
        failed.ProcessedAt.Should().BeNull();
        failed.Attempts.Should().Be(1);
        failed.LastError.Should().Be(nameof(InvalidOperationException), "the message text may hold secrets");

        _publisher.FailWith = null;
        _clock.Advance(_options.RetryDelay * 2);
        (await RelayPassAsync()).Should().Be(1);
        _publisher.Published.Should().ContainSingle();
        (await TheOutboxRowAsync()).ProcessedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task RunOnce_FailedRow_IsNotRetriedBeforeTheRetryDelay()
    {
        await CreateQuoteAsync();
        _publisher.FailWith = new InvalidOperationException();
        await RelayPassAsync();
        _publisher.FailWith = null;

        (await RelayPassAsync()).Should().Be(0);

        _publisher.Published.Should().BeEmpty();
    }

    // Part 2: the broker accepted the message but the process died before ProcessedAt was
    // saved (modelled by a publisher that records the message and then fails). The row is
    // published again after the lease expires, with the same id. Nothing is lost, one
    // duplicate is delivered, and the idempotent consumer applies the effect once.
    [Fact]
    public async Task RunOnce_CrashAfterPublishBeforeMark_RepublishesSameIdAndConsumerAppliesItOnce()
    {
        await CreateQuoteAsync();
        _publisher.FailAfterRecording = true;
        await RelayPassAsync();
        _publisher.FailAfterRecording = false;

        _clock.Advance(_options.LeaseDuration + TimeSpan.FromSeconds(1));
        (await RelayPassAsync()).Should().Be(1);

        _publisher.Published.Should().HaveCount(2);
        _publisher.Published.Select(e => e.EventId).Distinct().Should().ContainSingle();

        // What the broker hands the consumer, twice, with the shared MessageId.
        foreach (var delivered in _publisher.Published)
        {
            await using var db = NewContext();
            var processor = new IdempotentMessageProcessor(
                db, _clock, NullLogger<IdempotentMessageProcessor>.Instance);
            await processor.ProcessAsync(
                new AuthorQuoteCountHandler(db), delivered.EventId.ToString(),
                QuoteEventSerializer.Serialize(delivered), Ct);
        }

        await using var check = NewContext();
        (await check.AuthorQuoteCounts.SingleAsync(Ct)).Count.Should().Be(1);
    }

    [Fact]
    public async Task RunOnce_RowLeasedByAnotherRelay_IsNotPublishedAgain()
    {
        await CreateQuoteAsync();
        var gate = new TaskCompletionSource();
        var secondPass = Task.CompletedTask;
        var blocking = new RecordingPublisher
        {
            OnPublish = async () =>
            {
                // While relay A is mid-publish, relay B runs a full pass.
                secondPass = RelayPassAsync();
                await secondPass;
                gate.SetResult();
            }
        };

        await RelayPassAsync(blocking);
        await gate.Task;

        blocking.Published.Should().HaveCount(1);
        _publisher.Published.Should().BeEmpty("relay B found the row leased and skipped it");
    }

    // Relay B reads its candidate list, then relay A (publishing row 1) lets B run a whole
    // pass that publishes row 2. A's candidate list is now stale: it still shows row 2 as
    // pending. Only the atomic claim stops A from publishing row 2 a second time.
    [Fact]
    public async Task RunOnce_StaleCandidateAlreadyHandledByAnotherRelay_IsNotPublishedTwice()
    {
        await CreateQuoteAsync();
        _clock.Advance(TimeSpan.FromSeconds(1));
        await CreateQuoteAsync();

        var relayB = new RecordingPublisher();
        var relayA = new RecordingPublisher { OnPublish = () => RelayPassAsync(relayB) };

        await RelayPassAsync(relayA);

        var all = relayA.Published.Concat(relayB.Published).Select(e => e.EventId).ToList();
        all.Should().HaveCount(2).And.OnlyHaveUniqueItems("each row is published once, by exactly one relay");
        relayA.Published.Should().ContainSingle();
        relayB.Published.Should().ContainSingle();
    }

    [Fact]
    public async Task RunOnce_AfterMaxAttempts_StopsRetryingThePoisonRow()
    {
        _options.MaxAttempts = 2;
        _options.RetryDelay = TimeSpan.Zero;
        await CreateQuoteAsync();
        _publisher.FailWith = new InvalidOperationException();

        for (var i = 0; i < 4; i++)
        {
            await RelayPassAsync();
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        (await TheOutboxRowAsync()).Attempts.Should().Be(2);
        _publisher.PublishCalls.Should().Be(2);
    }

    [Fact]
    public async Task RunOnce_Shutdown_PropagatesCancellationAndLeavesTheRowUnsent()
    {
        await CreateQuoteAsync();
        using var shutdown = new CancellationTokenSource();
        var cancelling = new RecordingPublisher { OnPublish = () => { shutdown.Cancel(); shutdown.Token.ThrowIfCancellationRequested(); return Task.CompletedTask; } };

        var act = () => RelayPassWithTokenAsync(cancelling, shutdown.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        (await TheOutboxRowAsync()).ProcessedAt.Should().BeNull();
    }

    [Fact]
    public async Task RunOnce_PublisherHangs_TimesOutAndRecordsAFailure()
    {
        _options.PublishTimeout = TimeSpan.FromMilliseconds(50);
        _options.LeaseDuration = TimeSpan.FromMinutes(1);
        await CreateQuoteAsync();
        var hanging = new RecordingPublisher { Hang = true };

        (await RelayPassAsync(hanging)).Should().Be(0);

        var row = await TheOutboxRowAsync();
        row.ProcessedAt.Should().BeNull();
        row.LastError.Should().Be(nameof(TaskCanceledException));
    }

    [Fact]
    public void OutboxOptions_LeaseNotLongerThanPublishTimeout_IsInvalid()
    {
        new OutboxOptions { LeaseDuration = TimeSpan.FromSeconds(5), PublishTimeout = TimeSpan.FromSeconds(10) }
            .IsValid().Should().BeFalse();
        new OutboxOptions().IsValid().Should().BeTrue();
    }

    private sealed class FakeClock(DateTimeOffset start) : IClock
    {
        private DateTimeOffset _now = start;
        public DateTimeOffset UtcNow => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class RecordingPublisher : IQuoteEventPublisher
    {
        public List<QuoteCreatedEvent> Published { get; } = [];
        public int PublishCalls { get; private set; }
        public Exception? FailWith { get; set; }
        public bool FailAfterRecording { get; set; }
        public bool Hang { get; set; }
        public Func<Task>? OnPublish { get; set; }

        public async Task PublishAsync(QuoteCreatedEvent quoteEvent, CancellationToken ct)
        {
            PublishCalls++;
            if (Hang)
                await Task.Delay(Timeout.Infinite, ct);
            if (FailWith is not null)
                throw FailWith;
            if (OnPublish is not null)
                await OnPublish();

            Published.Add(quoteEvent);
            if (FailAfterRecording)
                throw new IOException("the process died before the row was marked sent");
        }
    }
}
