using Azure.Messaging.ServiceBus;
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
    private async Task<int> RelayPassAsync(IQuoteEventPublisher? publisher = null) =>
        (await RelayPassWithTokenAsync(publisher, Ct)).Sent;

    private Task<OutboxPassResult> FullPassAsync(IQuoteEventPublisher? publisher = null) =>
        RelayPassWithTokenAsync(publisher, Ct);

    private async Task<OutboxPassResult> RelayPassWithTokenAsync(IQuoteEventPublisher? publisher, CancellationToken ct)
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

    // ---- Retry policy: transient failures never run out of retries -------------------------

    // H1: a long outage used to use up a 10-attempt budget and strand the row for good.
    [Fact]
    public async Task RunOnce_ManyTransientFailures_NeverParksTheRowAndDeliversItOnceTheBrokerReturns()
    {
        await CreateQuoteAsync();
        _publisher.FailWith = new InvalidOperationException("broker down");

        for (var i = 0; i < 30; i++)
        {
            (await FullPassAsync()).BrokerUnavailable.Should().BeTrue();
            _clock.Advance(_options.MaxRetryDelay + TimeSpan.FromSeconds(1));
        }

        var stillPending = await TheOutboxRowAsync();
        stillPending.Attempts.Should().Be(30);
        stillPending.IsParked.Should().BeFalse();

        _publisher.FailWith = null;
        (await RelayPassAsync()).Should().Be(1);
        (await TheOutboxRowAsync()).ProcessedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task RunOnce_RepeatedFailures_DoubleTheDelayUpToTheCap()
    {
        await CreateQuoteAsync();
        _publisher.FailWith = new InvalidOperationException();
        var delays = new List<TimeSpan>();

        for (var i = 0; i < 10; i++)
        {
            var before = _clock.UtcNow.UtcDateTime;
            await RelayPassAsync();
            delays.Add((await TheOutboxRowAsync()).LockedUntil!.Value - before);
            _clock.Advance(_options.MaxRetryDelay + TimeSpan.FromSeconds(1));
        }

        delays.Take(3).Should().Equal(
            _options.RetryDelay, _options.RetryDelay * 2, _options.RetryDelay * 4);
        delays.Should().OnlyContain(d => d <= _options.MaxRetryDelay);
        delays.Last().Should().Be(_options.MaxRetryDelay, "5 s * 2^9 is far above the 5 minute cap");
    }

    [Fact]
    public void Backoff_GrowsByDoublingAndNeverExceedsTheCap_EvenForHugeAttemptCounts()
    {
        var options = new OutboxOptions { RetryDelay = TimeSpan.FromSeconds(5), MaxRetryDelay = TimeSpan.FromMinutes(5) };

        OutboxFailurePolicy.Backoff(1, options).Should().Be(TimeSpan.FromSeconds(5));
        OutboxFailurePolicy.Backoff(2, options).Should().Be(TimeSpan.FromSeconds(10));
        OutboxFailurePolicy.Backoff(6, options).Should().Be(TimeSpan.FromSeconds(160));
        OutboxFailurePolicy.Backoff(7, options).Should().Be(TimeSpan.FromMinutes(5), "320 s is capped");
        OutboxFailurePolicy.Backoff(int.MaxValue, options).Should().Be(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void Classify_SeparatesPermanentFromTransientFailures()
    {
        OutboxFailurePolicy.Classify(new InvalidEventException("bad")).Should().Be(OutboxFailureKind.Permanent);
        OutboxFailurePolicy.Classify(new ServiceBusException("too big", ServiceBusFailureReason.MessageSizeExceeded))
            .Should().Be(OutboxFailureKind.Permanent);

        OutboxFailurePolicy.Classify(new ServiceBusException("busy", ServiceBusFailureReason.ServiceBusy))
            .Should().Be(OutboxFailureKind.Transient);
        OutboxFailurePolicy.Classify(new ServiceBusException("no topic", ServiceBusFailureReason.MessagingEntityNotFound))
            .Should().Be(OutboxFailureKind.Transient);
        OutboxFailurePolicy.Classify(new TaskCanceledException()).Should().Be(OutboxFailureKind.Transient);
        OutboxFailurePolicy.Classify(new IOException()).Should().Be(OutboxFailureKind.Transient);
    }

    // ---- Permanent failures are parked, not lost, and do not block other rows --------------

    [Fact]
    public async Task RunOnce_UnreadablePayload_IsParkedAndNeverRetriedButTheBatchContinues()
    {
        await InsertRawRowAsync("this is not json", _clock.UtcNow.UtcDateTime);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await CreateQuoteAsync();

        var result = await FullPassAsync();

        result.Should().Be(new OutboxPassResult(1, BrokerUnavailable: false));
        _publisher.Published.Should().ContainSingle("the good row behind the poison row was still sent");
        await using (var db = NewContext())
        {
            var parked = await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.ProcessedAt == null, Ct);
            parked.IsParked.Should().BeTrue();
            parked.LastError.Should().Be(nameof(InvalidEventException));
        }

        _clock.Advance(TimeSpan.FromDays(365));
        (await FullPassAsync()).Should().Be(new OutboxPassResult(0, false), "a parked row is skipped for ever");
    }

    [Fact]
    public async Task RunOnce_ParkedRow_CanBeRecoveredBySettingLockedUntilToNull()
    {
        await CreateQuoteAsync();
        _publisher.FailWith = new ServiceBusException("too big", ServiceBusFailureReason.MessageSizeExceeded);
        await RelayPassAsync();
        (await TheOutboxRowAsync()).IsParked.Should().BeTrue();

        // The documented recovery step, once the cause is fixed.
        _publisher.FailWith = null;
        await using (var db = NewContext())
        {
            await db.OutboxMessages.ExecuteUpdateAsync(
                s => s.SetProperty(m => m.LockedUntil, (DateTime?)null), Ct);
        }

        (await RelayPassAsync()).Should().Be(1);
        (await TheOutboxRowAsync()).ProcessedAt.Should().NotBeNull();
    }

    // ---- A broker failure ends the pass; the rest of the batch is left alone ---------------

    // M1, and "messages not processed in the interrupted batch remain available".
    [Fact]
    public async Task RunOnce_TransientFailure_StopsTheBatchAndLeavesTheRemainingRowsUntouched()
    {
        for (var i = 0; i < 3; i++)
        {
            await CreateQuoteAsync();
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        _publisher.FailWith = new InvalidOperationException("broker down");

        var result = await FullPassAsync();

        result.BrokerUnavailable.Should().BeTrue();
        _publisher.PublishCalls.Should().Be(1, "the pass stopped at the first failure");
        await using (var db = NewContext())
        {
            var rows = await db.OutboxMessages.AsNoTracking().OrderBy(m => m.OccurredAt).ToListAsync(Ct);
            rows[0].Attempts.Should().Be(1);
            rows.Skip(1).Should().OnlyContain(r => r.Attempts == 0 && r.LockedUntil == null && r.ProcessedAt == null);
        }

        // Broker back: after the first row's backoff everything is delivered.
        _publisher.FailWith = null;
        _clock.Advance(_options.RetryDelay * 2);
        (await RelayPassAsync()).Should().Be(3);
    }

    // A failed row is retried after its backoff, with the same id.
    [Fact]
    public async Task RunOnce_FailedPublish_IsRetriedAfterTheBackoffWithTheSameMessageId()
    {
        await CreateQuoteAsync();
        var id = (await TheOutboxRowAsync()).Id;
        _publisher.FailWith = new InvalidOperationException();
        await RelayPassAsync();
        _publisher.FailWith = null;

        (await RelayPassAsync()).Should().Be(0, "still backing off");
        _clock.Advance(_options.RetryDelay + TimeSpan.FromSeconds(1));
        (await RelayPassAsync()).Should().Be(1);

        _publisher.Published.Should().ContainSingle().Which.EventId.Should().Be(id);
    }

    // ---- Failure bookkeeping is not corrupted by stale snapshots ---------------------------

    // The failure report must not touch a row that was meanwhile sent.
    [Fact]
    public async Task RunOnce_RowSentByAnotherRelayDuringTheFailure_IsNotOverwritten()
    {
        await CreateQuoteAsync();
        var failing = new RecordingPublisher
        {
            FailWith = new InvalidOperationException("late failure"),
            OnPublish = async () =>
            {
                await using var other = NewContext();
                await other.OutboxMessages.ExecuteUpdateAsync(
                    s => s.SetProperty(m => m.ProcessedAt, _clock.UtcNow.UtcDateTime), Ct);
            }
        };

        await RelayPassAsync(failing);

        var row = await TheOutboxRowAsync();
        row.ProcessedAt.Should().NotBeNull();
        row.Attempts.Should().Be(0);
        row.LastError.Should().BeNull();
    }

    // The attempt count is incremented by the database, not computed from the snapshot read at
    // the start of the pass. Here another relay records 5 failures while this pass is mid-publish.
    [Fact]
    public async Task RunOnce_AttemptsChangedByAnotherRelayDuringThePass_IsIncrementedNotOverwritten()
    {
        await CreateQuoteAsync();
        var failing = new RecordingPublisher
        {
            FailWith = new InvalidOperationException("broker down"),
            OnPublish = async () =>
            {
                await using var other = NewContext();
                await other.OutboxMessages.ExecuteUpdateAsync(s => s.SetProperty(m => m.Attempts, 5), Ct);
            }
        };

        await RelayPassAsync(failing);

        (await TheOutboxRowAsync()).Attempts.Should().Be(6);
    }

    // The statements in Day20/piece1/README.md, run for real. SQLite stores a Guid as UPPERCASE text
    // and compares text case-sensitively, so a lowercase id copied from a log line needs upper().
    [Fact]
    public async Task DocumentedRecoverySql_OnSqlite_FindsAndRecoversAParkedRowFromALowercaseLogId()
    {
        await CreateQuoteAsync();
        var logId = (await TheOutboxRowAsync()).Id.ToString(); // as logged: lowercase
        _publisher.FailWith = new ServiceBusException("too big", ServiceBusFailureReason.MessageSizeExceeded);
        await RelayPassAsync();
        _publisher.FailWith = null;
        await using var db = NewContext();

        var parked = await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS Value FROM OutboxMessages " +
            "WHERE ProcessedAt IS NULL AND LockedUntil = '9999-12-31 23:59:59.9999999'").SingleAsync(Ct);
        var plainMatch = await db.Database.ExecuteSqlRawAsync(
            "UPDATE OutboxMessages SET LockedUntil = NULL, Attempts = 0 WHERE Id = {0}", logId);
        var recovered = await db.Database.ExecuteSqlRawAsync(
            "UPDATE OutboxMessages SET LockedUntil = NULL, Attempts = 0 WHERE upper(Id) = upper({0})", logId);

        parked.Should().Be(1, "the documented date literal matches how SQLite stores the parking value");
        plainMatch.Should().Be(0, "a plain comparison with the lowercase id finds nothing on SQLite");
        recovered.Should().Be(1);
        (await RelayPassAsync()).Should().Be(1, "the recovered row is eligible again");
    }

    private async Task InsertRawRowAsync(string payload, DateTime occurredAt)
    {
        await using var db = NewContext();
        var quote = Quote.Create("Raw", "Text.", "internal:1").Value;
        db.Quotes.Add(quote);
        await db.SaveChangesAsync(Ct);
        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.NewGuid(), QuoteId = quote.Id, Type = nameof(QuoteCreatedEvent),
            Payload = payload, OccurredAt = occurredAt
        });
        await db.SaveChangesAsync(Ct);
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
        new OutboxOptions { RetryDelay = TimeSpan.Zero }.IsValid().Should().BeFalse("a zero delay is a tight retry loop");
        new OutboxOptions { RetryDelay = TimeSpan.FromMinutes(10), MaxRetryDelay = TimeSpan.FromMinutes(1) }
            .IsValid().Should().BeFalse("the cap cannot be below the first delay");
        new OutboxOptions { MaxRetryDelay = OutboxOptions.MaxAllowedRetryDelay }.IsValid().Should().BeTrue();
        new OutboxOptions { MaxRetryDelay = OutboxOptions.MaxAllowedRetryDelay + TimeSpan.FromTicks(1) }
            .IsValid().Should().BeFalse("MaxRetryDelay is capped at one day");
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
            if (OnPublish is not null)
                await OnPublish();
            if (FailWith is not null)
                throw FailWith;

            Published.Add(quoteEvent);
            if (FailAfterRecording)
                throw new IOException("the process died before the row was marked sent");
        }
    }
}
