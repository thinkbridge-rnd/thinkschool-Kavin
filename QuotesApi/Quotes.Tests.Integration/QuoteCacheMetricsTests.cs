using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Caching;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.Integration;

// HybridCache publishes its hit/miss/join/load events on a process-wide EventSource, so these
// tests run in the collection that never runs in parallel with another test: no other host can
// add to the counts being asserted.
[Collection(nameof(ProcessEnvironmentCollection))]
public sealed class QuoteCacheMetricsTests : IAsyncLifetime
{
    private const string Page1 = "/api/quotes?page=1&size=10";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestTimeProvider _time = new();
    private readonly CountingDistributedCache _l2;
    private QuotesApiFactory _factory = null!;
    private HttpClient _client = null!;
    private MeterCollector _metrics = null!;

    public QuoteCacheMetricsTests() => _l2 = new CountingDistributedCache(_time);

    public async ValueTask InitializeAsync()
    {
        _factory = new QuotesApiFactory
        {
            ConfigureServices = services =>
            {
                services.AddSingleton<TimeProvider>(_time);
#pragma warning disable CS0618 // MemoryCache (HybridCache's L1) still reads time through ISystemClock
                services.Configure<Microsoft.Extensions.Caching.Memory.MemoryCacheOptions>(o => o.Clock = new TestSystemClock(_time));
#pragma warning restore CS0618
                services.AddSingleton<IDistributedCache>(_l2);
            },
            SettingOverrides = new Dictionary<string, string?>
            {
                ["Caching:LocalExpiration"] = "00:00:10",
                ["Caching:Expiration"] = "00:01:00",
                ["Caching:InvalidationTimeout"] = "00:00:00.300",
            },
        };
        _client = await _factory.CreateAuthenticatedClientAsync(Ct);
        await _client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Author", "Seed quote."), Ct);
        _metrics = new MeterCollector(_factory.Services.GetRequiredService<IMeterFactory>());
    }

    public async ValueTask DisposeAsync()
    {
        _metrics.Dispose();
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task ColdThenWarmRequest_CountsOneMissOneDatabaseLoadAndOneL1Hit()
    {
        await _client.GetStringAsync(Page1, Ct); // cold: L1 miss, L2 miss, database load
        Assert.Equal(1, _metrics["quotes.cache.l1.misses"]);
        Assert.Equal(1, _metrics["quotes.cache.l2.misses"]);
        Assert.Equal(1, _metrics["quotes.cache.factory.executions"]);
        Assert.Equal(0, _metrics["quotes.cache.l1.hits"]);

        await _client.GetStringAsync(Page1, Ct); // warm: L1 hit only

        Assert.Equal(1, _metrics["quotes.cache.l1.hits"]);
        Assert.Equal(1, _metrics["quotes.cache.l1.misses"]);
        Assert.Equal(1, _metrics["quotes.cache.factory.executions"]);
    }

    [Fact]
    public async Task AfterL1Expiry_CountsAnL2HitAndNoDatabaseLoad()
    {
        await _client.GetStringAsync(Page1, Ct);
        _time.Advance(TimeSpan.FromSeconds(11)); // past L1 (10 s), inside L2 (60 s)

        await _client.GetStringAsync(Page1, Ct);

        Assert.Equal(1, _metrics["quotes.cache.l2.hits"]);
        Assert.Equal(1, _metrics["quotes.cache.factory.executions"]);
        Assert.Equal(2, _metrics["quotes.cache.l1.misses"]);
    }

    [Fact]
    public async Task ConcurrentColdRequests_CountEachJoinOnceAndOneDatabaseLoad()
    {
        _factory.CommandCancellation.Arm(); // hold the first query so the other requests overlap with it

        var requests = Enumerable.Range(0, 25).Select(_ => _client.GetStringAsync(Page1, Ct)).ToArray();
        await _factory.CommandCancellation.Started.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await TestWait.UntilAsync(() => _metrics["quotes.cache.stampede.joins"] == 24, "24 requests to join the load in progress", Ct);
        _factory.CommandCancellation.Continue();
        await Task.WhenAll(requests);

        Assert.Equal(1, _metrics["quotes.cache.factory.executions"]);
        Assert.Equal(24, _metrics["quotes.cache.stampede.joins"]);
        Assert.Equal(25, _metrics["quotes.cache.l1.misses"]); // joiners are L1 misses too: they are not L1 hits
        Assert.Equal(0, _metrics["quotes.cache.l1.hits"]);
    }

    [Fact]
    public async Task FailedDistributedInvalidation_CountsAnInvalidationFailure()
    {
        await _client.GetStringAsync(Page1, Ct);
        _l2.OnRemove = CountingDistributedCache.RemoveMode.Throw;

        using var response = await _client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Author", "Second quote."), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, _metrics["quotes.cache.invalidation.failures"]);
    }

    // Sums every measurement of this host's "QuotesApi.Cache" counters, by instrument name.
    internal sealed class MeterCollector : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly ConcurrentDictionary<string, long> _totals = new();

        public MeterCollector(IMeterFactory scope)
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == QuoteCacheMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, scope))
                    listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
                _totals.AddOrUpdate(instrument.Name, value, (_, current) => current + value));
            _listener.Start();
        }

        public long this[string name] => _totals.GetValueOrDefault(name);

        public void Dispose() => _listener.Dispose();
    }
}
