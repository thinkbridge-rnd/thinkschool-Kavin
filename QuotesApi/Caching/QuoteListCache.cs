using System.Diagnostics;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuotesApi.Models;
using QuotesApi.Repositories;

namespace QuotesApi.Caching;

// Read-through cache for one page of GET /api/quotes. The anonymous endpoint returns the same
// data to every caller and quotes have no tenant, so the key holds only the page and size:
// nothing about the caller can leak through it. HybridCache gives the stampede protection:
// concurrent misses for one key share a single factory call (one database query).
//
// Invalidation removes the known keys one by one (RemoveAsync) instead of using HybridCache
// tags. With Redis as L2, tag invalidation (RemoveByTagAsync) was measured to leave stale pages
// readable after a committed write, intermittently and depending on timing (see the Day 21
// report). Explicit removal has no timestamp logic to get wrong. It is possible because the
// cacheable key set is small and fixed: only the sizes in CachedSizes, only pages up to
// MaxCachedPage. Everything else is read straight from the database.
//
// L2 distrust. If the removal from Redis fails or times out, Redis may still hold the old page
// and would hand it back as soon as it is reachable again (observed: stale reads reappearing
// after fresh ones once the connection recovered). Memory (L1) is already cleared at that
// point, so for the next Expiration (the longest an old L2 entry can still live) this process
// does not READ L2: a miss goes to the database, and the fresh value is still WRITTEN to L2,
// which also overwrites the old copy. Normal L2 use resumes afterwards. This protects reads
// served by THIS process only; another replica can still read the old Redis entry (see report).
//
// Generation. A load that started before a write can finish after the invalidation and would
// store the old page under the key that was just cleared (in memory, and in Redis). The key
// therefore carries a generation number that every invalidation increments BEFORE it removes
// anything: a load keeps the key it started with, so its late result lands under an old
// generation that no current request reads. The number is per process.
//
// Epoch. Every process starts counting generations at 0, so on a shared Redis two instances (or
// one instance before and after a restart) would reach "g1" with different data and read each
// other's entries: an instance could miss its own committed write. The key therefore also carries
// a random epoch, fixed for the lifetime of the process (QuoteCacheEpoch). Each lifetime has its
// own namespace. This isolates namespaces only: an instance neither reads nor removes another
// instance's entries, so another instance can serve its cached page until that entry expires
// (LocalExpiration, then Expiration). The writing instance is always fresh. See the README.
//
// Scope. The shared factory outlives the request that started it (other requests may still be
// waiting when the first one is cancelled and its DI scope is disposed), so it must not use
// anything resolved from a request scope. It creates and owns its own scope.
public sealed class QuoteListCache(
    HybridCache cache,
    IServiceScopeFactory scopes,
    QuoteCacheEpoch epoch,
    IOptions<QuoteCacheOptions> options,
    TimeProvider time,
    ILogger<QuoteListCache> logger,
    QuoteCacheMetrics metrics)
{
    // The page sizes clients actually use (10 is the endpoint default). A fixed set keeps the
    // number of keys, and so memory, Redis size and invalidation work, bounded.
    public static readonly IReadOnlyList<int> CachedSizes = [10, 20, 50, 100];

    // Bump the version when the cached shape or the key layout changes, so old entries in Redis are never
    // read. v2 added the epoch; entries written under v1 (no epoch) are ignored and expire on their own.
    private const string KeyPrefix = "quotes:list:v2";

    // Incremented by every invalidation, before its removals. Part of every key.
    private long _generation;

    // UtcTicks until which L2 reads are skipped; 0 = L2 is trusted.
    private long _distributedCacheDistrustedUntilTicks;

    public bool IsCacheable(int page, int size) =>
        page <= options.Value.MaxCachedPage && CachedSizes.Contains(size);

    public bool IsDistributedCacheTrusted =>
        time.GetUtcNow().UtcTicks >= Volatile.Read(ref _distributedCacheDistrustedUntilTicks);

    public async Task<IReadOnlyList<QuoteResponse>> GetPageAsync(int page, int size, CancellationToken ct)
    {
        if (!IsCacheable(page, size))
            return await LoadAsync(scopes, page, size, ct);

        var settings = options.Value;
        var entryOptions = new HybridCacheEntryOptions
        {
            Expiration = settings.Expiration,
            LocalCacheExpiration = settings.LocalExpiration,
            // Skip only the READ of L2 while it is distrusted; the write still replaces an old copy.
            Flags = IsDistributedCacheTrusted ? null : HybridCacheEntryFlags.DisableDistributedCacheRead,
        };

        return await cache.GetOrCreateAsync(
            Key(Volatile.Read(ref _generation), page, size),
            (scopes, page, size),
            static async (state, token) => await LoadAsync(state.scopes, state.page, state.size, token),
            entryOptions,
            cancellationToken: ct);
    }

    // Removes every page that GetPageAsync can have stored, from memory and from Redis, and
    // never throws: the write is already committed, so a cache problem must not fail it.
    // Every RemoveAsync clears L1 synchronously when it is started, before anything is awaited,
    // so L1 is cleared for all keys whatever Redis does. Only the L2 part is waited for, and only
    // up to InvalidationTimeout for all keys together (not once per key).
    public async Task InvalidateAllAsync()
    {
        var settings = options.Value;
        var started = Stopwatch.GetTimestamp();
        // First move every new read to a new generation, then clear what the old one stored.
        var retired = Interlocked.Increment(ref _generation) - 1;
        var removals = AllKeys(retired).Select(StartRemoval).ToArray();
        var all = Task.WhenAll(removals);

        try
        {
            await all.WaitAsync(settings.InvalidationTimeout);
        }
        catch (Exception ex)
        {
            // A removal that is still running after the timeout may fail later; observe it so it is
            // not reported as an unobserved task exception.
            _ = all.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

            var distrustedUntil = DistrustDistributedCache(settings.Expiration);
            metrics.InvalidationFailed();
            logger.LogWarning(ex,
                "Quote list cache: distributed invalidation failed after a committed write ({Outcome}). Memory is cleared; " +
                "L2 reads are skipped until {DistrustedUntil:O}. Keys={Keys}, Elapsed={ElapsedMs:0}ms, Timeout={TimeoutMs:0}ms.",
                ex is TimeoutException ? "timed out" : "failed", distrustedUntil, removals.Length,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds, settings.InvalidationTimeout.TotalMilliseconds);
        }
    }

    private Task StartRemoval(string key)
    {
        try
        {
            return cache.RemoveAsync(key, CancellationToken.None).AsTask();
        }
        catch (Exception ex)
        {
            return Task.FromException(ex); // a synchronous failure must not skip the keys after it
        }
    }

    private DateTimeOffset DistrustDistributedCache(TimeSpan duration)
    {
        var until = time.GetUtcNow() + duration;
        long current;
        do
        {
            current = Volatile.Read(ref _distributedCacheDistrustedUntilTicks);
            if (current >= until.UtcTicks)
                return new DateTimeOffset(current, TimeSpan.Zero); // a longer period is already running
        }
        while (Interlocked.CompareExchange(ref _distributedCacheDistrustedUntilTicks, until.UtcTicks, current) != current);

        return until;
    }

    private IEnumerable<string> AllKeys(long generation)
    {
        for (var page = 1; page <= options.Value.MaxCachedPage; page++)
        {
            foreach (var size in CachedSizes)
                yield return Key(generation, page, size);
        }
    }

    // quotes:list:v2:{epoch}:g{generation}:{page}:{size}. The epoch names this process lifetime, the
    // generation names the invalidations within it, so two lifetimes never share a key.
    private string Key(long generation, int page, int size) => $"{KeyPrefix}:{epoch.Value}:g{generation}:{page}:{size}";

    // Runs inside the shared factory, so it owns its scope (and DbContext) and disposes it only
    // when the load has finished, whichever request started it and whether or not that one is gone.
    private static async Task<IReadOnlyList<QuoteResponse>> LoadAsync(
        IServiceScopeFactory scopes, int page, int size, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IQuoteRepository>();
        var quotes = await repository.GetAllAsync(page, size, ct);
        return quotes.Select(QuoteResponse.From).ToList();
    }
}
