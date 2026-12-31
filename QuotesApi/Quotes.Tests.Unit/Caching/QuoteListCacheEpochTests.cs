using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using QuotesApi.Caching;
using QuotesApi.Messaging;
using QuotesApi.Models;
using QuotesApi.Repositories;
using Xunit;

namespace Quotes.Tests.Unit.Caching;

// Several application instances (or one instance across a restart) share one Redis. Every
// instance counts generations from 0, so without a per-lifetime epoch in the key two of them
// would reach "g1" with different data. These tests drive the real QuoteListCache, once per
// simulated instance, on ONE shared custom L2. The L2 is a custom type on purpose: HybridCache
// ignores the plain in-memory IDistributedCache as an L2, so that would prove nothing.
//
// The fixed epoch only isolates namespaces. It does not invalidate across instances, and the
// tests that say "stale" pin that documented limitation.
public sealed class QuoteListCacheEpochTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 4, 5, 6, 7, 8, TimeSpan.Zero));
    private readonly SharedL2 _l2;
    private readonly FakeDatabase _database = new();
    private readonly List<CacheInstance> _instances = [];

    public QuoteListCacheEpochTests()
    {
        _l2 = new SharedL2(_time);
        _database.Add("q1");
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var instance in _instances)
            await instance.DisposeAsync();
    }

    private CacheInstance Start(string epoch)
    {
        var instance = new CacheInstance(_l2, _database, _time, QuoteCacheEpoch.From(epoch));
        _instances.Add(instance);
        return instance;
    }

    [Fact]
    public async Task TwoInstances_ReachingTheSameGeneration_UseDifferentKeys()
    {
        var a = Start("aaaa");
        var b = Start("bbbb");
        await a.ReadAsync(_l2);
        await b.ReadAsync(_l2);
        await a.WriteAsync("q2");   // each instance's first write: both move to generation 1
        await b.WriteAsync("q3");

        await a.ReadAsync(_l2);
        await b.ReadAsync(_l2);

        _l2.Keys().Should().Contain(["quotes:list:v2:aaaa:g1:1:10", "quotes:list:v2:bbbb:g1:1:10"])
            .And.OnlyHaveUniqueItems();
        _l2.Keys().Should().OnlyContain(k => k.StartsWith("quotes:list:v2:aaaa:") || k.StartsWith("quotes:list:v2:bbbb:"));
    }

    [Fact]
    public async Task WritingInstance_AtTheSameGenerationAsAnotherInstance_SeesItsOwnWrite()
    {
        var a = Start("aaaa");
        var b = Start("bbbb");
        await a.ReadAsync(_l2);
        await a.WriteAsync("q2");                         // A is at g1 and caches the page there
        (await a.ReadAsync(_l2)).Should().Equal("q1", "q2");

        await b.WriteAsync("q3");                         // B goes g0 -> g1: the same number A already used

        (await b.ReadAsync(_l2)).Should().Equal("q1", "q2", "q3"); // B must not pick up A's g1 entry
    }

    [Fact]
    public async Task Restart_WithANewEpoch_DoesNotReuseTheOldLifetimesEntries()
    {
        var before = Start("aaaa");
        await before.WriteAsync("q2");                    // generation 1 in the first lifetime
        (await before.ReadAsync(_l2)).Should().Equal("q1", "q2"); // its entry is now in the shared L2
        await before.DisposeAsync();                      // process ends; Redis keeps the entry for its TTL

        var after = Start("bbbb");                        // restart: generation counts from 0 again
        await after.WriteAsync("q3");

        (await after.ReadAsync(_l2)).Should().Equal("q1", "q2", "q3");
    }

    [Fact]
    public async Task OtherInstance_StaysStaleUntilItsOwnEntryExpires_WhileTheWriterIsFresh()
    {
        // The documented limitation, pinned: an instance does not learn about another instance's write.
        var a = Start("aaaa");
        var b = Start("bbbb");
        await a.ReadAsync(_l2);
        await b.ReadAsync(_l2);                           // B caches [q1] in memory and in L2 (its own namespace)

        await a.WriteAsync("q2");

        (await a.ReadAsync(_l2)).Should().Equal("q1", "q2");                  // the writer is fresh at once
        (await b.ReadAsync(_l2)).Should().Equal("q1");                        // B: memory entry
        _time.Advance(TimeSpan.FromSeconds(11));                              // past L1 (10 s), inside L2 (60 s)
        (await b.ReadAsync(_l2)).Should().Equal("q1");                        // B: its own L2 entry
        _time.Advance(TimeSpan.FromSeconds(50));                              // past L2 (60 s from its creation)
        (await b.ReadAsync(_l2)).Should().Equal("q1", "q2");                  // B finally loads from the database
    }

    [Fact]
    public async Task InvalidatingInstance_RemovesOnlyItsOwnNamespace()
    {
        var a = Start("aaaa");
        var b = Start("bbbb");
        await a.ReadAsync(_l2);
        await b.ReadAsync(_l2);

        await a.WriteAsync("q2");

        _l2.Keys().Should().Contain("quotes:list:v2:bbbb:g0:1:10");           // B's entry was not touched
        _l2.Keys().Should().NotContain("quotes:list:v2:aaaa:g0:1:10");        // A removed its own
        _l2.RemovedKeys.Should().OnlyContain(k => k.StartsWith("quotes:list:v2:aaaa:"));
    }

    [Fact]
    public async Task RedisDown_AfterARestart_ReadsAndWritesStillSucceedAgainstTheDatabase()
    {
        var first = Start("aaaa");
        await first.ReadAsync(_l2);
        await first.DisposeAsync();
        _l2.Down = true;                                  // Redis is unreachable when the process restarts

        var restarted = Start("bbbb");
        var read = await restarted.ReadAsync(_l2);
        var write = () => restarted.WriteAsync("q2");     // the write itself does not depend on Redis
        await write.Should().NotThrowAsync();

        read.Should().Equal("q1");
        (await restarted.ReadAsync(_l2)).Should().Equal("q1", "q2");
    }

    [Fact]
    public async Task RedisBackAfterAnOutage_RestartedInstanceServesTheCurrentData()
    {
        // Outage plus restart. The failed invalidation also starts the L2 distrust period, which covers the
        // earlier lifetime's entry too; the epoch isolation itself is pinned by the tests above.
        var first = Start("aaaa");
        await first.ReadAsync(_l2);                        // the first lifetime leaves [q1] in L2 at g0
        await first.DisposeAsync();
        _l2.Down = true;
        var restarted = Start("bbbb");
        await restarted.WriteAsync("q2");                  // while Redis is down: committed, invalidation fails and is absorbed
        _l2.Down = false;                                  // Redis returns, still holding the first lifetime's entry

        _time.Advance(TimeSpan.FromSeconds(11));           // memory is cold again, inside the old entry's TTL
        var seen = await restarted.ReadAsync(_l2);

        seen.Should().Equal("q1", "q2");
    }

    public sealed class QuoteCacheEpochTypeTests
    {
        [Fact]
        public void Create_ReturnsA128BitLowerCaseHexValue()
        {
            var epoch = QuoteCacheEpoch.Create();

            epoch.Value.Should().MatchRegex("^[0-9a-f]{32}$");
            epoch.ToString().Should().Be(epoch.Value);
        }

        [Fact]
        public void Create_ManyEpochs_AreAllDifferent()
        {
            var values = Enumerable.Range(0, 1000).Select(_ => QuoteCacheEpoch.Create().Value).ToList();

            values.Should().OnlyHaveUniqueItems();
        }

        [Fact]
        public void Value_OfOneEpoch_NeverChanges()
        {
            var epoch = QuoteCacheEpoch.Create();
            var first = epoch.Value;

            epoch.Value.Should().Be(first);
        }

        [Theory]
        [InlineData("")]
        [InlineData("A")]            // upper case is not produced; rejecting it keeps keys canonical
        [InlineData("a:b")]          // the key separator
        [InlineData("a b")]
        [InlineData("ä")]
        public void From_InvalidValue_Throws(string value)
        {
            var act = () => QuoteCacheEpoch.From(value);

            act.Should().Throw<ArgumentException>();
        }

        [Fact]
        public void From_TooLongValue_Throws()
        {
            var act = () => QuoteCacheEpoch.From(new string('a', 65));

            act.Should().Throw<ArgumentException>();
        }

        [Fact]
        public void From_ValidValue_IsKept()
        {
            QuoteCacheEpoch.From("abc123").Value.Should().Be("abc123");
        }
    }

    // ---- test doubles ------------------------------------------------------------------------------

    private sealed class FakeDatabase
    {
        private readonly List<string> _authors = [];
        private int _loads;

        // Number of times the page was read from the "database" (a cache miss that loaded).
        public int Loads => Volatile.Read(ref _loads);

        public void Add(string author) { lock (_authors) _authors.Add(author); }

        public List<Quote> Snapshot()
        {
            Interlocked.Increment(ref _loads);
            lock (_authors) return _authors.Select(a => Quote.Create(a, "text", "owner:1").Value!).ToList();
        }
    }

    private sealed class StubRepository(FakeDatabase database) : IQuoteRepository
    {
        public Task<List<Quote>> GetAllAsync(int page, int size, CancellationToken ct) => Task.FromResult(database.Snapshot());
        public Task<Quote?> GetByIdAsync(int id, CancellationToken ct) => Task.FromResult<Quote?>(null);
        public Task<Quote> CreateAsync(Quote quote, Func<Quote, QuoteCreatedEvent>? buildEvent, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(int id, CancellationToken ct) => throw new NotSupportedException();
    }

    // One simulated application instance: its own HybridCache (so its own L1) and its own QuoteListCache,
    // on the shared L2. A write is "commit to the database, then invalidate", as the decorator does.
    private sealed class CacheInstance : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly FakeDatabase _database;
        public QuoteListCache Cache { get; }

        public CacheInstance(IDistributedCache l2, FakeDatabase database, FakeTimeProvider time, QuoteCacheEpoch epoch)
        {
            _database = database;
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddMetrics();
            services.AddSingleton(l2);
            services.AddSingleton<TimeProvider>(time);
#pragma warning disable CS0618 // MemoryCache (HybridCache's L1) still reads time through ISystemClock
            services.Configure<Microsoft.Extensions.Caching.Memory.MemoryCacheOptions>(o => o.Clock = new TestSystemClock(time));
#pragma warning restore CS0618
            services.AddHybridCache();
            services.AddScoped<IQuoteRepository>(_ => new StubRepository(database));
            _provider = services.BuildServiceProvider();

            Cache = new QuoteListCache(
                _provider.GetRequiredService<HybridCache>(),
                _provider.GetRequiredService<IServiceScopeFactory>(),
                epoch,
                Options.Create(new QuoteCacheOptions()),
                time,
                NullLogger<QuoteListCache>.Instance,
                new QuoteCacheMetrics(_provider.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>()));
        }

        public async Task WriteAsync(string author)
        {
            _database.Add(author);
            await Cache.InvalidateAllAsync();
        }

        // Page 1, size 10: the authors. Afterwards waits (bounded) until the background L2 write of a
        // fresh load has landed, so the next step sees the shared L2 in a settled state.
        public async Task<string[]> ReadAsync(SharedL2 l2)
        {
            var setsBefore = l2.Sets;
            var loadsBefore = _database.Loads;
            var page = await Cache.GetPageAsync(1, 10, Ct);
            if (_database.Loads != loadsBefore && !l2.Down)
                await TestPoll.UntilAsync(() => l2.Sets > setsBefore, "the L2 write after a load", Ct);
            return page.Select(q => q.Author).ToArray();
        }

        public ValueTask DisposeAsync() => _provider.DisposeAsync();
    }

#pragma warning disable CS0618
    private sealed class TestSystemClock(TimeProvider time) : Microsoft.Extensions.Internal.ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }
#pragma warning restore CS0618

    // A custom IDistributedCache (not MemoryDistributedCache, which HybridCache discards as an L2).
    // Honours absolute expiry on the test clock; Down = every call fails like a dead connection.
    internal sealed class SharedL2(TimeProvider time) : IDistributedCache
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<string, (byte[] Value, DateTimeOffset? ExpiresAt)> _entries = [];
        private readonly List<string> _removed = [];
        private int _sets;

        public bool Down { get; set; }
        public int Sets => Volatile.Read(ref _sets);
        public IReadOnlyList<string> RemovedKeys { get { lock (_lock) return [.. _removed]; } }

        public List<string> Keys()
        {
            lock (_lock)
            {
                var now = time.GetUtcNow();
                return _entries.Where(e => e.Value.ExpiresAt is null || e.Value.ExpiresAt > now).Select(e => e.Key)
                    .Where(k => !k.StartsWith("__", StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal).ToList();
            }
        }

        public byte[]? Get(string key)
        {
            ThrowIfDown();
            lock (_lock)
            {
                if (!_entries.TryGetValue(key, out var entry))
                    return null;
                if (entry.ExpiresAt is { } at && at <= time.GetUtcNow())
                {
                    _entries.Remove(key);
                    return null;
                }
                return entry.Value;
            }
        }

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult(Get(key));

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
        {
            ThrowIfDown();
            var expiresAt = options.AbsoluteExpiration
                ?? (options.AbsoluteExpirationRelativeToNow is { } span ? time.GetUtcNow() + span : (DateTimeOffset?)null);
            Interlocked.Increment(ref _sets);
            lock (_lock) _entries[key] = (value, expiresAt);
        }

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        {
            Set(key, value, options);
            return Task.CompletedTask;
        }

        public void Refresh(string key) { }
        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;

        public void Remove(string key)
        {
            ThrowIfDown();
            lock (_lock)
            {
                _entries.Remove(key);
                _removed.Add(key);
            }
        }

        public Task RemoveAsync(string key, CancellationToken token = default)
        {
            Remove(key);
            return Task.CompletedTask;
        }

        private void ThrowIfDown()
        {
            if (Down)
                throw new InvalidOperationException("Simulated distributed cache outage.");
        }
    }

    private static class TestPoll
    {
        // Bounded polling for something a background task produces; never a fixed wait.
        public static async Task UntilAsync(Func<bool> condition, string what, CancellationToken ct)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                    throw new TimeoutException($"Timed out waiting for {what}.");
                await Task.Delay(5, ct);
            }
        }
    }
}
