using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Models;
using QuotesApi.Repositories;
using Xunit;

namespace Quotes.Tests.Integration;

// Day 21 reliability regressions: what happens when requests overlap with each other, with a
// cancellation, or with a committed write. They need exact counts of cache joins, so they run in
// the collection that never runs in parallel with another test (HybridCache publishes its events
// on a process-wide EventSource). Nothing here sleeps for a fixed time: each test waits for the
// event it needs (a join counter, a scope disposal, a held database read), bounded by a timeout.
[Collection(nameof(ProcessEnvironmentCollection))]
public sealed class QuoteListCacheConcurrencyTests : IAsyncLifetime
{
    private const string Page1 = "/api/quotes?page=1&size=10";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestTimeProvider _time = new();
    private readonly CountingDistributedCache _l2;
    private readonly HeldReadGate _gate = new();
    private readonly ListRequestScopeTracker _scopes = new();
    private QuotesApiFactory _factory = null!;
    private HttpClient _client = null!;
    private QuoteCacheMetricsTests.MeterCollector _metrics = null!;

    public QuoteListCacheConcurrencyTests() => _l2 = new CountingDistributedCache(_time);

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
                InstallHeldReadGate(services);
                InstallScopeTracking(services);
            },
            SettingOverrides = new Dictionary<string, string?>
            {
                ["Caching:LocalExpiration"] = "00:00:10",
                ["Caching:Expiration"] = "00:01:00",
                ["Caching:InvalidationTimeout"] = "00:00:00.300",
            },
        };
        _client = await _factory.CreateAuthenticatedClientAsync(Ct);
        _metrics = new QuoteCacheMetricsTests.MeterCollector(_factory.Services.GetRequiredService<IMeterFactory>());
    }

    public async ValueTask DisposeAsync()
    {
        _metrics.Dispose();
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task GetQuotes_ConcurrentRequestsForColdKey_RunOneDatabaseQuery()
    {
        await SeedAsync(3);
        _factory.DatabaseCommands.Reset();
        _factory.CommandCancellation.Arm(); // hold the first query so the others really overlap with it

        var requests = Enumerable.Range(0, 25).Select(_ => _client.GetStringAsync(Page1, Ct)).ToArray();
        await _factory.CommandCancellation.Started.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await TestWait.UntilAsync(() => Joins == 24, "24 requests to join the load in progress", Ct);
        _factory.CommandCancellation.Continue();
        var bodies = await Task.WhenAll(requests);

        Assert.Single(bodies.Distinct());
        Assert.Equal(1, _factory.DatabaseCommands.Count);
    }

    [Fact]
    public async Task GetQuotes_FirstCallerCancelledWhileOthersWait_OthersStillSucceedWithOneQuery()
    {
        await SeedAsync(3);
        _factory.DatabaseCommands.Reset();
        _factory.CommandCancellation.Arm();
        using var cancelFirst = new CancellationTokenSource();

        var first = _client.GetAsync(Page1, cancelFirst.Token);
        await _factory.CommandCancellation.Started.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var others = Enumerable.Range(0, 3).Select(_ => _client.GetAsync(Page1, Ct)).ToArray();
        await TestWait.UntilAsync(() => Joins == 3, "3 requests to join the load in progress", Ct);

        // The first request leaves; once its DI scope is disposed, the shared load is still running.
        await cancelFirst.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await _scopes.NextDisposedAsync(Ct);
        _factory.CommandCancellation.Continue();
        var responses = await Task.WhenAll(others);

        foreach (var response in responses)
        {
            using (response)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(3, (await response.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct))!.Count);
            }
        }
        Assert.Equal(1, _factory.DatabaseCommands.Count);
    }

    [Fact]
    public async Task GetQuotes_LoaderFails_FailureIsNotCachedAndALaterRequestRetries()
    {
        await SeedAsync(2);
        _factory.DatabaseCommands.Reset();

        HttpStatusCode failed;
        using (_factory.DatabaseFailure.Arm(() => new InvalidOperationException("simulated loader failure")))
        {
            using var response = await _client.GetAsync(Page1, Ct);
            failed = response.StatusCode;
        }
        using var retry = await _client.GetAsync(Page1, Ct);
        var afterRetry = _factory.DatabaseCommands.Count;
        using var cached = await _client.GetAsync(Page1, Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, failed); // an unexpected loader exception is an unhandled error, not a 2xx
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(2, (await retry.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct))!.Count); // the failure was not stored
        Assert.Equal(afterRetry, _factory.DatabaseCommands.Count);                                // and the success is
    }

    [Fact]
    public async Task GetQuotes_ReadInFlightDuringACommittedWrite_NextReadIsNotTheStaleResult()
    {
        await SeedAsync(2);
        _gate.Arm();
        var oldRead = _client.GetAsync(Page1, Ct);
        await _gate.ReadDone.WaitAsync(TimeSpan.FromSeconds(10), Ct);      // the query has read 2 quotes and is held

        await CreateAsync("Late Author", "Committed while the old read was in flight."); // commit + invalidation complete
        _gate.Release();
        using var old = await oldRead;                                      // the old reader may see the old page
        var next = await _client.GetFromJsonAsync<List<QuoteResponse>>(Page1, Ct);

        Assert.Equal(HttpStatusCode.OK, old.StatusCode);
        Assert.Equal(3, next!.Count); // it must not be the 2-quote result the in-flight load stored afterwards
    }

    [Fact]
    public async Task GetQuotes_ReadInFlightDuringACommittedWrite_StaleResultIsNotServedFromTheDistributedCacheEither()
    {
        await SeedAsync(2);
        _gate.Arm();
        var oldRead = _client.GetAsync(Page1, Ct);
        await _gate.ReadDone.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await CreateAsync("Late Author", "Committed while the old read was in flight.");
        var setsBefore = _l2.Sets;
        _gate.Release();
        using var old = await oldRead;
        await TestWait.UntilAsync(() => _l2.Sets > setsBefore, "the old load to be written to L2", Ct);
        _time.Advance(TimeSpan.FromSeconds(11)); // past L1 (10 s), inside L2 (60 s): the next read can only come from L2 or the database
        var next = await _client.GetFromJsonAsync<List<QuoteResponse>>(Page1, Ct);

        Assert.Equal(3, next!.Count);
    }

    private long Joins => _metrics["quotes.cache.stampede.joins"];

    private async Task SeedAsync(int count)
    {
        for (var n = 1; n <= count; n++)
            await CreateAsync($"Author {n:00}", $"Synthetic quote {n:00}.");
    }

    private async Task CreateAsync(string author, string text)
    {
        using var response = await _client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest(author, text), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // Wraps the registered repository so a read can be held AFTER its query returned: that is the
    // moment a load has read the old data but has not stored it yet. The database interceptor can
    // only hold a command before it runs, which would let the query see the newer data.
    private void InstallHeldReadGate(IServiceCollection services)
    {
        var registered = services.Last(d => d.ServiceType == typeof(IQuoteRepository));
        services.Remove(registered);
        services.AddScoped<IQuoteRepository>(provider =>
            new HeldReadQuoteRepository((IQuoteRepository)registered.ImplementationFactory!(provider), _gate));
    }

    // Reports when a GET /api/quotes request's DI scope is disposed: the moment anything that
    // request resolved from DI stops being usable.
    private void InstallScopeTracking(IServiceCollection services)
    {
        services.AddSingleton(_scopes);
        services.AddScoped<ListRequestScopeProbe>();
        services.AddTransient<IStartupFilter, ListRequestScopeProbeStartupFilter>();
    }
}

internal static class TestWait
{
    // Bounded polling for a condition another thread produces. A short poll interval, never a
    // fixed wait for something to "probably" have happened.
    public static async Task UntilAsync(Func<bool> condition, string what, CancellationToken ct, int timeoutSeconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"Timed out after {timeoutSeconds} s waiting for {what}.");
            await Task.Delay(5, ct);
        }
    }
}

internal sealed class HeldReadGate
{
    private TaskCompletionSource _readDone = NewSignal();
    private TaskCompletionSource _release = NewSignal();
    private int _armed;

    public Task ReadDone => _readDone.Task;

    public void Arm()
    {
        _readDone = NewSignal();
        _release = NewSignal();
        Volatile.Write(ref _armed, 1);
    }

    public void Release() => _release.TrySetResult();

    public async Task HoldAfterReadAsync()
    {
        if (Interlocked.Exchange(ref _armed, 0) == 0)
            return;
        _readDone.TrySetResult();
        await _release.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal sealed class HeldReadQuoteRepository(IQuoteRepository inner, HeldReadGate gate) : IQuoteRepository
{
    public async Task<List<Quote>> GetAllAsync(int page, int size, CancellationToken ct)
    {
        var quotes = await inner.GetAllAsync(page, size, ct);
        await gate.HoldAfterReadAsync();
        return quotes;
    }

    public Task<Quote?> GetByIdAsync(int id, CancellationToken ct) => inner.GetByIdAsync(id, ct);

    public Task<Quote> CreateAsync(Quote quote, Func<Quote, QuotesApi.Messaging.QuoteCreatedEvent>? buildEvent, CancellationToken ct) =>
        inner.CreateAsync(quote, buildEvent, ct);

    public Task<bool> DeleteAsync(int id, CancellationToken ct) => inner.DeleteAsync(id, ct);
}

internal sealed class ListRequestScopeTracker
{
    private readonly SemaphoreSlim _disposed = new(0);

    public void ScopeDisposed() => _disposed.Release();

    public async Task NextDisposedAsync(CancellationToken ct)
    {
        if (!await _disposed.WaitAsync(TimeSpan.FromSeconds(10), ct))
            throw new TimeoutException("Timed out waiting for a GET /api/quotes request scope to be disposed.");
    }
}

internal sealed class ListRequestScopeProbe(ListRequestScopeTracker tracker) : IAsyncDisposable
{
    public bool IsListRequest { get; set; }

    public ValueTask DisposeAsync()
    {
        if (IsListRequest)
            tracker.ScopeDisposed();
        return ValueTask.CompletedTask;
    }
}

internal sealed class ListRequestScopeProbeStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, pipeline) =>
        {
            var probe = context.RequestServices.GetRequiredService<ListRequestScopeProbe>();
            probe.IsListRequest = HttpMethods.IsGet(context.Request.Method)
                && context.Request.Path.Equals("/api/quotes", StringComparison.OrdinalIgnoreCase);
            await pipeline();
        });
        next(app);
    };
}
