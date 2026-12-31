using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Diagnostics.Tracing;

namespace QuotesApi.Caching;

// Turns HybridCache's own diagnostic events into System.Diagnostics.Metrics counters, because
// HybridCache 10.11.1 has no Meter of its own (it has the "Microsoft-Extensions-HybridCache"
// EventSource). One counter increment per library event, so nothing is derived or estimated.
//
// How the numbers relate (verified in QuoteCacheMetricsTests):
//   requests              = l1.hits + l1.misses
//   l1.misses             = stampede.joins + l2.hits + l2.misses + l2.failures + (misses that skipped L2)
//   factory.executions    = database loads. A request that joined a load in progress counts as an
//                           l1.miss and a stampede.join, but NOT as a factory execution.
// "Hit rate" below means hits / (hits + misses) of ONE layer; it is not "requests that avoided SQL".
//
// The event source is process-wide: counts mix if several HybridCache instances live in one
// process (this API has one; tests that read these counters run one at a time).
public sealed class QuoteCacheMetrics : EventListener, IHostedService
{
    public const string MeterName = "QuotesApi.Cache";
    private const string HybridCacheEventSource = "Microsoft-Extensions-HybridCache";

    // The base constructor reports already-existing event sources before this class's own
    // constructor body has run, so they are queued and enabled afterwards.
    private readonly ConcurrentQueue<EventSource> _pending = new();
    private readonly Meter _meter;
    private readonly Counter<long> _l1Hits;
    private readonly Counter<long> _l1Misses;
    private readonly Counter<long> _l2Hits;
    private readonly Counter<long> _l2Misses;
    private readonly Counter<long> _l2Failures;
    private readonly Counter<long> _stampedeJoins;
    private readonly Counter<long> _factoryExecutions;
    private readonly Counter<long> _factoryFailures;
    private readonly Counter<long> _invalidationFailures;
    private volatile bool _ready;

    public QuoteCacheMetrics(IMeterFactory meterFactory)
    {
        _meter = meterFactory.Create(MeterName);
        _l1Hits = _meter.CreateCounter<long>("quotes.cache.l1.hits", "{request}", "Requests answered from process memory.");
        _l1Misses = _meter.CreateCounter<long>("quotes.cache.l1.misses", "{request}", "Requests not found in memory (includes requests that then joined a load in progress).");
        _l2Hits = _meter.CreateCounter<long>("quotes.cache.l2.hits", "{request}", "Memory misses answered from the distributed cache (Redis).");
        _l2Misses = _meter.CreateCounter<long>("quotes.cache.l2.misses", "{request}", "Memory misses not found in the distributed cache.");
        _l2Failures = _meter.CreateCounter<long>("quotes.cache.l2.failures", "{operation}", "Distributed cache operations that failed (read or write).");
        _stampedeJoins = _meter.CreateCounter<long>("quotes.cache.stampede.joins", "{request}", "Requests that waited for a load already running for the same key.");
        _factoryExecutions = _meter.CreateCounter<long>("quotes.cache.factory.executions", "{execution}", "Loads from the database (the cache factory ran).");
        _factoryFailures = _meter.CreateCounter<long>("quotes.cache.factory.failures", "{execution}", "Database loads that failed.");
        _invalidationFailures = _meter.CreateCounter<long>("quotes.cache.invalidation.failures", "{invalidation}", "Distributed invalidations after a write that failed or timed out.");

        _ready = true;
        while (_pending.TryDequeue(out var source))
            Enable(source);
    }

    public void InvalidationFailed() => _invalidationFailures.Add(1);

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (eventSource.Name != HybridCacheEventSource)
            return;

        if (_ready)
            Enable(eventSource);
        else
            _pending.Enqueue(eventSource);
    }

    // Verbose is the level of the hit/miss/join/load events.
    private void Enable(EventSource source) => EnableEvents(source, EventLevel.Verbose, EventKeywords.All);

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        switch (e.EventName)
        {
            case "LocalCacheHit": _l1Hits.Add(1); break;
            case "LocalCacheMiss": _l1Misses.Add(1); break;
            case "DistributedCacheHit": _l2Hits.Add(1); break;
            case "DistributedCacheMiss": _l2Misses.Add(1); break;
            case "DistributedCacheFailed": _l2Failures.Add(1); break;
            case "StampedeJoin": _stampedeJoins.Add(1); break;
            case "UnderlyingDataQueryStart": _factoryExecutions.Add(1); break;
            case "UnderlyingDataQueryFailed": _factoryFailures.Add(1); break;
        }
    }

    // The listener lives for the whole process; it is created with the host so no event is missed.
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override void Dispose()
    {
        _meter.Dispose();
        base.Dispose();
    }
}
