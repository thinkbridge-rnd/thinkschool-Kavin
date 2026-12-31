using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.Integration;

// Day 21: GET /api/quotes is served through HybridCache (L1 memory, optional L2 distributed).
// Every assertion about "did the database run" uses the exact EF Core command count, never time.
public sealed class QuoteListCacheTests : IAsyncLifetime
{
    private const string Page1 = "/api/quotes?page=1&size=10";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestTimeProvider _time = new();
    private readonly CountingDistributedCache _l2;
    private QuotesApiFactory _factory = null!;

    public QuoteListCacheTests() => _l2 = new CountingDistributedCache(_time);
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync() => await StartAsync(_l2);

    private async Task StartAsync(IDistributedCache l2)
    {
        _factory = new QuotesApiFactory
        {
            ConfigureServices = services =>
            {
                services.AddSingleton<TimeProvider>(_time);
#pragma warning disable CS0618 // MemoryCache (HybridCache's L1) still reads time through ISystemClock
                services.Configure<Microsoft.Extensions.Caching.Memory.MemoryCacheOptions>(o => o.Clock = new TestSystemClock(_time));
#pragma warning restore CS0618
                services.AddSingleton(l2);
            },
            SettingOverrides = new Dictionary<string, string?>
            {
                ["Caching:LocalExpiration"] = "00:00:10",
                ["Caching:Expiration"] = "00:01:00",
                ["Caching:MaxCachedPage"] = "5",
                ["Caching:InvalidationTimeout"] = "00:00:00.300",
            },
        };
        _client = await _factory.CreateAuthenticatedClientAsync(Ct);
    }

    [Fact]
    public async Task GetQuotes_FirstRequest_QueriesDatabaseOnce()
    {
        await SeedAsync(3);
        _factory.DatabaseCommands.Reset();

        using var response = await _client.GetAsync(Page1, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, _factory.DatabaseCommands.Count);
    }

    [Fact]
    public async Task GetQuotes_StoresTheEntryUnderTheKeyVersionAndTheHostEpoch()
    {
        await SeedAsync(2);
        var setsBefore = _l2.Sets;

        await _client.GetStringAsync(Page1, Ct);
        await TestWait.UntilAsync(() => _l2.Sets > setsBefore, "the L2 write after the load", Ct);

        var epoch = _factory.Services.GetRequiredService<QuotesApi.Caching.QuoteCacheEpoch>().Value;
        Assert.Matches("^[0-9a-f]{32}$", epoch);
        Assert.Contains($"quotes:list:v2:{epoch}:g2:1:10", _l2.Keys()); // seeding made two writes: generation 2
    }

    [Fact]
    public async Task GetQuotes_SecondRequest_IsServedFromCacheWithoutDatabase()
    {
        await SeedAsync(3);
        var first = await _client.GetStringAsync(Page1, Ct);
        _factory.DatabaseCommands.Reset();

        var second = await _client.GetStringAsync(Page1, Ct);

        Assert.Equal(first, second);
        Assert.Equal(0, _factory.DatabaseCommands.Count);
    }

    [Fact]
    public async Task GetQuotes_DifferentPages_AreCachedIndependently()
    {
        await SeedAsync(12);
        _factory.DatabaseCommands.Reset();

        var a = await _client.GetStringAsync("/api/quotes?page=1&size=10", Ct);
        var b = await _client.GetStringAsync("/api/quotes?page=2&size=10", Ct);
        Assert.NotEqual(a, b);
        Assert.Equal(2, _factory.DatabaseCommands.Count);

        Assert.Equal(a, await _client.GetStringAsync("/api/quotes?page=1&size=10", Ct));
        Assert.Equal(b, await _client.GetStringAsync("/api/quotes?page=2&size=10", Ct));
        Assert.Equal(2, _factory.DatabaseCommands.Count);
    }

    [Fact]
    public async Task GetQuotes_ConcurrentRequestsForDifferentKeys_RunOneQueryEach()
    {
        await SeedAsync(12);
        _factory.DatabaseCommands.Reset();

        var requests = Enumerable.Range(0, 30)
            .Select(n => _client.GetStringAsync($"/api/quotes?page={n % 3 + 1}&size=10", Ct))
            .ToArray();
        await Task.WhenAll(requests);

        Assert.Equal(3, _factory.DatabaseCommands.Count);
    }

    [Fact]
    public async Task GetQuotes_AfterCreate_ReturnsTheNewQuote()
    {
        await SeedAsync(2);
        var before = await _client.GetFromJsonAsync<List<QuoteResponse>>(Page1, Ct);

        var id = (await CreateAsync("Late Author", "Added after the list was cached."));
        var after = await _client.GetFromJsonAsync<List<QuoteResponse>>(Page1, Ct);

        Assert.Equal(2, before!.Count);
        Assert.Contains(after!, q => q.Id == id);
    }

    [Fact]
    public async Task GetQuotes_AfterDelete_NoLongerReturnsTheDeletedQuote()
    {
        var ids = await SeedAsync(3);
        Assert.Contains(await _client.GetFromJsonAsync<List<QuoteResponse>>(Page1, Ct) ?? [], q => q.Id == ids[1]);

        using var delete = await _client.DeleteAsync($"/api/quotes/{ids[1]}", Ct);
        var after = await _client.GetFromJsonAsync<List<QuoteResponse>>(Page1, Ct);

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.DoesNotContain(after!, q => q.Id == ids[1]);
    }

    [Fact]
    public async Task Delete_AfterListWasCached_StillChecksTheDatabase()
    {
        var ids = await SeedAsync(2);
        await _client.GetStringAsync(Page1, Ct);

        using var first = await _client.DeleteAsync($"/api/quotes/{ids[0]}", Ct);
        using var second = await _client.DeleteAsync($"/api/quotes/{ids[0]}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode); // an ownership/existence read is never cached
    }

    [Fact]
    public async Task GetQuotes_AfterLocalExpiry_ReadsAgainFromTheDistributedCacheNotTheDatabase()
    {
        await SeedAsync(3);
        await _client.GetStringAsync(Page1, Ct);
        await _client.GetStringAsync(Page1, Ct);
        var readsWhileInMemory = _l2.Gets;
        _factory.DatabaseCommands.Reset();

        _time.Advance(TimeSpan.FromSeconds(11)); // past L1 (10 s), inside L2 (60 s)
        await _client.GetStringAsync(Page1, Ct);

        Assert.Equal(0, _factory.DatabaseCommands.Count);
        Assert.Equal(readsWhileInMemory + 1, _l2.Gets); // an L1 hit never touched L2; the expired L1 did, once
    }

    [Fact]
    public async Task GetQuotes_AfterFullExpiry_QueriesDatabaseAgain()
    {
        await SeedAsync(3);
        await _client.GetStringAsync(Page1, Ct);
        _factory.DatabaseCommands.Reset();

        _time.Advance(TimeSpan.FromSeconds(61)); // past both L1 and L2
        await _client.GetStringAsync(Page1, Ct);

        Assert.Equal(1, _factory.DatabaseCommands.Count);
    }

    [Fact]
    public async Task GetQuotes_PageBeyondMaxCachedPage_IsNeverCached()
    {
        await SeedAsync(2);
        _factory.DatabaseCommands.Reset();

        await _client.GetStringAsync("/api/quotes?page=6&size=10", Ct);
        await _client.GetStringAsync("/api/quotes?page=6&size=10", Ct);

        Assert.Equal(2, _factory.DatabaseCommands.Count); // unbounded page numbers must not grow the cache
    }

    [Fact]
    public async Task GetQuotes_SizeOutsideTheCachedSet_IsNeverCached()
    {
        await SeedAsync(2);
        _factory.DatabaseCommands.Reset();

        await _client.GetStringAsync("/api/quotes?page=1&size=7", Ct);
        await _client.GetStringAsync("/api/quotes?page=1&size=7", Ct);

        Assert.Equal(2, _factory.DatabaseCommands.Count); // arbitrary sizes must not multiply the keys
    }

    [Theory]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(50)]
    [InlineData(100)]
    public async Task GetQuotes_AfterCreate_EveryCachedSizeIsInvalidated(int size)
    {
        await SeedAsync(1);
        var url = $"/api/quotes?page=1&size={size}";
        Assert.Single((await _client.GetFromJsonAsync<List<QuoteResponse>>(url, Ct))!);

        await CreateAsync("Another", "Second quote.");

        Assert.Equal(2, (await _client.GetFromJsonAsync<List<QuoteResponse>>(url, Ct))!.Count);
    }

    [Fact]
    public async Task GetQuotes_InvalidPagination_Returns400AndTouchesNothing()
    {
        _factory.DatabaseCommands.Reset();

        using var response = await _client.GetAsync("/api/quotes?page=0&size=10", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _factory.DatabaseCommands.Count);
    }

    [Fact]
    public async Task GetQuotes_ServicePath_IsNotCached()
    {
        // The service read path is authorised separately and deliberately left uncached. Warm the
        // public list first, so a cache that had leaked onto the service path would answer from it.
        await SeedAsync(2);
        await _client.GetStringAsync(Page1, Ct);
        _factory.DatabaseCommands.Reset();

        for (var call = 1; call <= 2; call++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/service/quotes?page=1&size=10");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Bearer", TestJwt.CreateEntra(_factory, scopes: null, roles: ["Quotes.Read"]));
            using var response = await _client.SendAsync(request, Ct);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(2, (await response.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct))!.Count);
            Assert.Equal(call, _factory.DatabaseCommands.Count); // every service read ran its own query
        }
    }

    // A write that fails never reaches the invalidation: the cached page must stay in use, nothing may
    // be removed from L2, and no "invalidation failed" warning may be logged. If the generation had
    // advanced, the next read would miss and go to the database.
    [Fact]
    public async Task Create_DatabaseWriteFails_KeepsTheCachedPageAndStartsNoInvalidation()
    {
        await SeedAsync(2);
        var cached = await _client.GetStringAsync(Page1, Ct);
        var removesBefore = _l2.Removes;

        HttpStatusCode failed;
        using (_factory.DatabaseFailure.Arm(() => new InvalidOperationException("simulated write failure"), writesOnly: true))
        {
            using var response = await _client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Failing Author", "Never stored."), Ct);
            failed = response.StatusCode;
        }
        _factory.DatabaseCommands.Reset(); // the failed write's own command is not what is being counted
        var afterFailure = await _client.GetStringAsync(Page1, Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, failed);
        Assert.Equal(cached, afterFailure);                  // the same cached page
        Assert.Equal(0, _factory.DatabaseCommands.Count);    // served without the database: the generation did not move
        Assert.Equal(removesBefore, _l2.Removes);            // no invalidation was started
        Assert.DoesNotContain(_factory.Logs.Events, e => CapturingLogSink.CategoryOf(e).Contains("QuoteListCache"));
    }

    [Fact]
    public async Task Delete_DatabaseWriteFails_KeepsTheCachedPageAndStartsNoInvalidation()
    {
        var ids = await SeedAsync(2);
        var cached = await _client.GetStringAsync(Page1, Ct);
        var removesBefore = _l2.Removes;

        HttpStatusCode failed;
        using (_factory.DatabaseFailure.Arm(() => new InvalidOperationException("simulated write failure"), writesOnly: true))
        {
            using var response = await _client.DeleteAsync($"/api/quotes/{ids[0]}", Ct);
            failed = response.StatusCode;
        }
        _factory.DatabaseCommands.Reset(); // the failed write's own command is not what is being counted
        var afterFailure = await _client.GetStringAsync(Page1, Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, failed);
        Assert.Equal(cached, afterFailure);
        Assert.Equal(0, _factory.DatabaseCommands.Count);
        Assert.Equal(removesBefore, _l2.Removes);
        Assert.DoesNotContain(_factory.Logs.Events, e => CapturingLogSink.CategoryOf(e).Contains("QuoteListCache"));
    }

    [Fact]
    public async Task Delete_QuoteNotFound_KeepsTheCachedPageAndStartsNoInvalidation()
    {
        await SeedAsync(2);
        var cached = await _client.GetStringAsync(Page1, Ct);
        var removesBefore = _l2.Removes;
        _factory.DatabaseCommands.Reset();

        using var delete = await _client.DeleteAsync("/api/quotes/99999", Ct);
        var afterDelete = await _client.GetStringAsync(Page1, Ct);

        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal(cached, afterDelete);
        Assert.Equal(removesBefore, _l2.Removes);            // nothing was deleted, so nothing is invalidated
    }

    [Fact]
    public async Task GetQuotes_DistributedCacheFailing_StillServesFromDatabase()
    {
        await DisposeAsync();
        await StartAsync(new ThrowingDistributedCache());
        await SeedAsync(3);
        _factory.DatabaseCommands.Reset();

        using var response = await _client.GetAsync(Page1, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, (await response.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct))!.Count);
    }

    [Fact]
    public async Task Create_DistributedCacheFailing_StillSucceedsAndListIsFresh()
    {
        await DisposeAsync();
        await StartAsync(new ThrowingDistributedCache());
        await _client.GetStringAsync(Page1, Ct);

        var id = await CreateAsync("Author", "Written while the distributed cache is down.");
        var after = await _client.GetFromJsonAsync<List<QuoteResponse>>(Page1, Ct);

        Assert.Contains(after!, q => q.Id == id);
    }

    // ---- Day 21 review fixes ------------------------------------------------------------

    [Fact]
    public async Task GetQuotes_PageEqualToMaxCachedPage_IsCached()
    {
        await SeedAsync(1);
        _factory.DatabaseCommands.Reset();

        await _client.GetStringAsync("/api/quotes?page=5&size=10", Ct); // MaxCachedPage is 5
        await _client.GetStringAsync("/api/quotes?page=5&size=10", Ct);

        Assert.Equal(1, _factory.DatabaseCommands.Count);
    }

    [Fact]
    public async Task GetQuotes_AfterCreate_LastCachedPageIsInvalidated()
    {
        await SeedAsync(1);
        await _client.GetStringAsync("/api/quotes?page=5&size=10", Ct); // empty page, cached
        await CreateAsync("Another", "Second quote.");
        _factory.DatabaseCommands.Reset();

        await _client.GetStringAsync("/api/quotes?page=5&size=10", Ct);

        Assert.Equal(1, _factory.DatabaseCommands.Count); // the entry was dropped, so it is read again
    }

    [Fact]
    public async Task GetQuotes_AfterCreate_PageTwoShowsTheNewQuote()
    {
        await SeedAsync(11); // page 2 of size 10 holds 1 quote
        Assert.Single((await _client.GetFromJsonAsync<List<QuoteResponse>>("/api/quotes?page=2&size=10", Ct))!);

        await CreateAsync("Another", "Twelfth quote.");

        Assert.Equal(2, (await _client.GetFromJsonAsync<List<QuoteResponse>>("/api/quotes?page=2&size=10", Ct))!.Count);
    }

    [Fact]
    public async Task GetQuotes_AfterDelete_PageTwoNoLongerShowsTheDeletedQuote()
    {
        var ids = await SeedAsync(12); // page 2 of size 10 holds ids[10] and ids[11]
        Assert.Equal(2, (await _client.GetFromJsonAsync<List<QuoteResponse>>("/api/quotes?page=2&size=10", Ct))!.Count);

        using var delete = await _client.DeleteAsync($"/api/quotes/{ids[11]}", Ct);
        var page2 = await _client.GetFromJsonAsync<List<QuoteResponse>>("/api/quotes?page=2&size=10", Ct);

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal([ids[10]], page2!.Select(q => q.Id));
    }

    [Fact]
    public async Task GetQuotes_AfterFailedDistributedInvalidation_DoesNotReadTheStaleDistributedEntry()
    {
        await SeedAsync(2);
        await _client.GetStringAsync(Page1, Ct); // L1 and L2 now hold the 2-quote page
        _l2.OnRemove = CountingDistributedCache.RemoveMode.Throw; // the removal cannot reach L2: its copy stays stale
        await CreateAsync("Late Author", "Written while the L2 removal fails.");
        var readsBefore = _l2.Gets;

        var after = await _client.GetFromJsonAsync<List<QuoteResponse>>(Page1, Ct);

        Assert.Equal(3, after!.Count);       // fresh, not the stale 2-quote copy from L2
        Assert.Equal(readsBefore, _l2.Gets); // L2 was not even consulted
    }

    [Fact]
    public async Task GetQuotes_AfterDistrustPeriod_ReadsTheDistributedCacheAgain()
    {
        await SeedAsync(2);
        await _client.GetStringAsync(Page1, Ct);
        _l2.OnRemove = CountingDistributedCache.RemoveMode.Throw;
        await CreateAsync("Late Author", "Written while the L2 removal fails.");
        _l2.OnRemove = CountingDistributedCache.RemoveMode.Normal;
        await _client.GetStringAsync(Page1, Ct);

        _time.Advance(TimeSpan.FromSeconds(61)); // distrust lasts as long as the longest L2 entry (60 s)
        var readsBefore = _l2.Gets;
        var after = await _client.GetFromJsonAsync<List<QuoteResponse>>(Page1, Ct);

        Assert.Equal(3, after!.Count);
        Assert.True(_l2.Gets > readsBefore, "L2 should be trusted and read again once the distrust period is over");
    }

    [Fact]
    public async Task GetQuotes_InsideDistrustPeriodAfterL1Expiry_StillDoesNotReadTheDistributedCache()
    {
        await SeedAsync(2);
        await _client.GetStringAsync(Page1, Ct);
        _l2.OnRemove = CountingDistributedCache.RemoveMode.Throw;
        await CreateAsync("Late Author", "Written while the L2 removal fails.");

        _time.Advance(TimeSpan.FromSeconds(30)); // inside the 60 s period, past L1 (10 s)
        var readsBefore = _l2.Gets;
        await _client.GetStringAsync(Page1, Ct);

        Assert.Equal(readsBefore, _l2.Gets);
    }

    [Fact]
    public async Task GetQuotes_AfterHealthyInvalidation_StillReadsTheDistributedCache()
    {
        await SeedAsync(2);
        await _client.GetStringAsync(Page1, Ct);
        await CreateAsync("Late Author", "Written while L2 is healthy.");
        var readsBefore = _l2.Gets;

        var after = await _client.GetFromJsonAsync<List<QuoteResponse>>(Page1, Ct);

        Assert.Equal(3, after!.Count);
        Assert.True(_l2.Gets > readsBefore, "a healthy L2 must not be distrusted");
    }

    [Fact]
    public async Task Create_DistributedRemovalNeverCompletes_ReturnsPromptlyAndKeepsTheLocalInvalidation()
    {
        await SeedAsync(2);
        await _client.GetStringAsync(Page1, Ct);
        _l2.OnRemove = CountingDistributedCache.RemoveMode.Hang;

        var started = System.Diagnostics.Stopwatch.StartNew();
        using var response = await _client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Late Author", "Written while L2 hangs."), Ct)
            .WaitAsync(TimeSpan.FromSeconds(5), Ct); // a regression must fail, not hang the run
        started.Stop();
        var after = await _client.GetFromJsonAsync<List<QuoteResponse>>(Page1, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode); // the committed write is reported as a success
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(3), $"the write took {started.Elapsed}; the invalidation bound is 300 ms");
        Assert.Equal(3, after!.Count);                             // L1 invalidation was not lost
    }

    [Fact]
    public async Task Create_DistributedRemovalFails_LogsAWarningWithContext()
    {
        await SeedAsync(1);
        await _client.GetStringAsync(Page1, Ct);
        _l2.OnRemove = CountingDistributedCache.RemoveMode.Throw;

        await CreateAsync("Late Author", "Written while the L2 removal fails.");

        var warning = Assert.Single(_factory.Logs.Events, e =>
            e.Level == Serilog.Events.LogEventLevel.Warning
            && CapturingLogSink.CategoryOf(e).Contains("QuoteListCache"));
        Assert.NotNull(warning.Exception);
        Assert.NotNull(CapturingLogSink.ValueOf(warning, "Keys"));
        Assert.NotNull(CapturingLogSink.ValueOf(warning, "DistrustedUntil"));
    }

    private async Task<List<int>> SeedAsync(int count)
    {
        var ids = new List<int>();
        for (var n = 1; n <= count; n++)
            ids.Add(await CreateAsync($"Author {n:00}", $"Synthetic quote {n:00}."));
        return ids;
    }

    private async Task<int> CreateAsync(string author, string text)
    {
        using var response = await _client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest(author, text), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct))!.Id;
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _factory?.Dispose();
        return ValueTask.CompletedTask;
    }
}

// A clock the test moves by hand. HybridCache and its memory cache read time from TimeProvider.
// Every read also moves it one millisecond: tag invalidation compares an entry's creation time
// with the invalidation time, and a frozen clock would make them equal (entry always invalid).
internal sealed class TestTimeProvider : TimeProvider
{
    private readonly Lock _lock = new();
    private DateTimeOffset _now = new(2026, 4, 5, 6, 7, 8, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow()
    {
        lock (_lock)
        {
            _now += TimeSpan.FromMilliseconds(1);
            return _now;
        }
    }

    public void Advance(TimeSpan by)
    {
        lock (_lock) _now += by;
    }
}

// In-memory stand-in for Redis (L2) that counts reads and expires entries on the test clock.
internal sealed class CountingDistributedCache(TimeProvider time) : IDistributedCache
{
    // What RemoveAsync does: Normal removes; Throw fails like a dead connection; Hang never
    // completes, like a command waiting for a connection that never comes.
    public enum RemoveMode { Normal, Throw, Hang }

    public RemoveMode OnRemove { get; set; } = RemoveMode.Normal;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, (byte[] Value, DateTimeOffset? ExpiresAt)> _entries = [];
    private int _gets;
    private int _sets;
    private int _removes;

    public int Gets => Volatile.Read(ref _gets);
    public int Sets => Volatile.Read(ref _sets);

    // The keys currently stored (tag-invalidation markers excluded).
    public List<string> Keys()
    {
        lock (_lock)
            return _entries.Keys.Where(k => !k.StartsWith("__MSFT_HCT__", StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    // Calls to RemoveAsync, whatever their outcome. A completed invalidation removes every cached key,
    // so "no removals" is how a test sees that no invalidation was started.
    public int Removes => Volatile.Read(ref _removes);

    public byte[]? Get(string key)
    {
        // Tag-invalidation markers are read on every call; only the data entries are counted.
        if (!key.StartsWith("__MSFT_HCT__", StringComparison.Ordinal))
            Interlocked.Increment(ref _gets);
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
        lock (_lock) _entries.Remove(key);
    }

    public Task RemoveAsync(string key, CancellationToken token = default)
    {
        Interlocked.Increment(ref _removes);
        switch (OnRemove)
        {
            case RemoveMode.Throw:
                return Task.FromException(new InvalidOperationException("Simulated distributed cache outage."));
            case RemoveMode.Hang:
                return new TaskCompletionSource().Task;
            default:
                Remove(key);
                return Task.CompletedTask;
        }
    }
}

// Stands in for "Redis is unreachable": every operation fails the way a dead connection does.
internal sealed class ThrowingDistributedCache : IDistributedCache
{
    private static InvalidOperationException Down() => new("Simulated distributed cache outage.");
    public byte[]? Get(string key) => throw Down();
    public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => throw Down();
    public void Refresh(string key) => throw Down();
    public Task RefreshAsync(string key, CancellationToken token = default) => throw Down();
    public void Remove(string key) => throw Down();
    public Task RemoveAsync(string key, CancellationToken token = default) => throw Down();
    public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw Down();
    public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => throw Down();
}

#pragma warning disable CS0618
internal sealed class TestSystemClock(TimeProvider time) : Microsoft.Extensions.Internal.ISystemClock
{
    public DateTimeOffset UtcNow => time.GetUtcNow();
}
#pragma warning restore CS0618
