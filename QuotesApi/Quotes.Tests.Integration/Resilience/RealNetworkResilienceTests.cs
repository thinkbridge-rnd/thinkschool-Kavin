using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Polly.CircuitBreaker;
using Polly.Timeout;
using QuotesApi.Extensions;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Integration.Resilience;

// The registered resilience pipeline (AddHttpClient + AddQuotesResilience, exactly as the API
// registers it) against a real Kestrel/TLS/TCP server, in real time. The fast unit tests use a
// fake handler and virtual time; these prove the same behaviour over actual sockets. Values are
// small so every test is bounded by a few seconds, and set through HttpResilienceOptions.
public sealed class RealNetworkResilienceTests : IAsyncLifetime
{
    private const string ClientName = "loopback-dependency";
    private static readonly TimeSpan BreakDuration = TimeSpan.FromMilliseconds(800);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private LoopbackServer _server = null!;
    private ServiceProvider _provider = null!;
    private readonly ListLoggerProvider _logs = new();

    public async ValueTask InitializeAsync()
    {
        _server = await LoopbackServer.StartAsync();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(_logs).SetMinimumLevel(LogLevel.Information));
        services.Configure<HttpResilienceOptions>(o =>
        {
            o.InitialRetryDelay = TimeSpan.FromMilliseconds(20);
            o.MaxRetryDelay = TimeSpan.FromMilliseconds(100);
            o.AttemptTimeout = TimeSpan.FromMilliseconds(400);
            o.TotalTimeout = TimeSpan.FromSeconds(3);
            o.BreakerMinimumThroughput = 4;
            o.BreakerBreakDuration = BreakDuration;
        });
        services.AddHttpClient(ClientName, c => c.BaseAddress = _server.BaseAddress)
            .AddQuotesResilience()
            .ConfigurePrimaryHttpMessageHandler(_server.PinnedHandler);
        _provider = services.BuildServiceProvider();
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        await _server.DisposeAsync();
    }

    private HttpClient Client() => _provider.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName);

    private IReadOnlyList<string> Messages => _logs.Messages(HttpResilience.LoggerCategory);

    [Fact]
    public async Task TransientFailuresThenSuccess_OverRealTcp_AreRetried()
    {
        _server.FailNext(2, HttpStatusCode.ServiceUnavailable);

        using var response = await Client().GetAsync("/resource", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, _server.RequestCount("/resource"));
        Assert.Equal(2, Messages.Count(m => m.StartsWith("HTTP retry")));
        Assert.Contains(Messages, m => m.Contains("retry 1 of 3") && m.Contains(ClientName) && m.Contains("HTTP 503"));
    }

    [Fact]
    public async Task BadGatewayThenSuccess_IsRetried()
    {
        _server.FailNext(1, HttpStatusCode.BadGateway);

        using var response = await Client().GetAsync("/resource", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, _server.RequestCount());
    }

    [Fact]
    public async Task SlowResponse_AttemptTimeoutFires_AndTheRetrySucceeds()
    {
        _server.DelayNext(1, TimeSpan.FromSeconds(5)); // far beyond the 400 ms attempt timeout

        var clock = Stopwatch.StartNew();
        using var response = await Client().GetAsync("/resource", Ct);
        clock.Stop();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, _server.RequestCount());
        Assert.Contains(Messages, m => m.StartsWith("HTTP attempt timeout of 400 ms"));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed}: the hung attempt must not be waited out");
    }

    [Fact]
    public async Task EveryAttemptHangs_TotalTimeoutEndsTheWholeOperation_AndTheFailureIsNotSwallowed()
    {
        // Attempts of 400 ms plus short backoffs: 3 s of total budget cannot be exceeded.
        _server.DelayNext(20, TimeSpan.FromSeconds(30));
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<HttpResilienceOptions>(o =>
        {
            o.InitialRetryDelay = TimeSpan.FromMilliseconds(20);
            o.MaxRetryDelay = TimeSpan.FromMilliseconds(100);
            o.AttemptTimeout = TimeSpan.FromMilliseconds(400);
            o.TotalTimeout = TimeSpan.FromMilliseconds(1000);
            o.BreakerMinimumThroughput = 50; // keep the circuit out of this test
        });
        services.AddHttpClient("tight").AddQuotesResilience().ConfigurePrimaryHttpMessageHandler(_server.PinnedHandler);
        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("tight");

        var clock = Stopwatch.StartNew();
        var act = () => client.GetAsync(new Uri(_server.BaseAddress, "/resource"), Ct);
        var failure = await Assert.ThrowsAsync<TimeoutRejectedException>(act);
        clock.Stop();

        Assert.NotNull(failure);
        // 1 s budget. Without it the four 400 ms attempts plus backoff would take at least
        // 1.6 s, so an upper bound of 1.5 s proves the TOTAL timeout (not retry exhaustion) ended it.
        Assert.InRange(clock.Elapsed, TimeSpan.FromMilliseconds(900), TimeSpan.FromMilliseconds(1500));
        Assert.True(_server.RequestCount("/resource") is >= 2 and <= 3);
    }

    [Fact]
    public async Task PersistentFailure_FinalResponseReturned_CircuitOpens_ThenRejectsWithoutContactingTheServer()
    {
        _server.FailAlways(HttpStatusCode.ServiceUnavailable);

        using var last = await Client().GetAsync("/resource", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, last.StatusCode); // returned, not swallowed
        Assert.Equal(4, _server.RequestCount()); // 1 + 3 retries = the minimum throughput
        Assert.Contains(Messages, m => m.StartsWith("HTTP circuit opened"));

        int contacted = _server.RequestCount();
        for (int i = 0; i < 3; i++)
            await Assert.ThrowsAsync<BrokenCircuitException>(() => Client().GetAsync("/resource", Ct));
        Assert.Equal(contacted, _server.RequestCount());
    }

    [Fact]
    public async Task OpenCircuit_AfterTheBreakDurationAndRecovery_HalfOpensAndCloses()
    {
        _server.FailAlways(HttpStatusCode.ServiceUnavailable);
        using (await Client().GetAsync("/resource", Ct)) { } // opens
        await Assert.ThrowsAsync<BrokenCircuitException>(() => Client().GetAsync("/resource", Ct));

        _server.Heal();
        HttpStatusCode? status = null;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (status is null && DateTime.UtcNow < deadline)
        {
            try
            {
                using var response = await Client().GetAsync("/resource", Ct);
                status = response.StatusCode;
            }
            catch (BrokenCircuitException)
            {
                await Task.Delay(100, Ct); // still inside the break duration
            }
        }

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(Messages, m => m.StartsWith("HTTP circuit half-open"));
        Assert.Contains(Messages, m => m.StartsWith("HTTP circuit closed"));
        using var again = await Client().GetAsync("/resource", Ct); // closed: normal traffic
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }

    [Fact]
    public async Task PostFailure_IsNotRetried_AndTheFailureIsReturned()
    {
        _server.FailAlways(HttpStatusCode.ServiceUnavailable);

        using var response = await Client().PostAsync("/resource", new StringContent("{}"), Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, _server.RequestCount("/resource"));
        Assert.Equal("POST", _server.Requests.Single().Method);
        Assert.DoesNotContain(Messages, m => m.StartsWith("HTTP retry"));
    }

    [Fact]
    public async Task CallerCancellation_StopsTheRealRequest_WithoutRetryOrCircuitFailure()
    {
        _server.DelayNext(1, TimeSpan.FromSeconds(30));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromMilliseconds(150));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client().GetAsync("/resource", cts.Token));

        Assert.Equal(1, _server.RequestCount("/resource"));
        Assert.DoesNotContain(Messages, m => m.StartsWith("HTTP retry"));
        using var next = await Client().GetAsync("/resource", Ct); // not counted as a failure
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    }

    [Fact]
    public async Task Certificate_NotThePinnedOne_IsRejected()
    {
        // The pinned handler trusts exactly one certificate: a second server with its own
        // certificate must fail the TLS handshake, which shows validation is not disabled.
        await using var other = await LoopbackServer.StartAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpClient("wrong-pin").ConfigurePrimaryHttpMessageHandler(_server.PinnedHandler);
        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("wrong-pin");

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri(other.BaseAddress, "/resource"), Ct));
        Assert.Equal(0, other.RequestCount());
    }
}

internal sealed class ListLoggerProvider : ILoggerProvider
{
    private readonly List<(string Category, string Message)> _entries = [];

    public IReadOnlyList<string> Messages(string category)
    {
        lock (_entries) return _entries.Where(e => e.Category == category).Select(e => e.Message).ToList();
    }

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);
    public void Dispose() { }

    private sealed class Logger(string category, List<(string, string)> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (entries) entries.Add((category, formatter(state, exception)));
        }
    }
}
