using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using QuotesApi.Extensions;
using QuotesApi.Services;

namespace Quotes.Tests.Unit.Http;

// Builds the REAL registration (AddHttpClient + AddQuotesResilience) and replaces only
// the bottom of the stack, the network, with a scripted handler. Time is virtual, so
// 10-second budgets and 15-second break durations cost no wall-clock time.
internal sealed class ResilienceTestHarness : IDisposable
{
    public const string ClientName = "test-client";

    private readonly ServiceProvider _provider;

    public ResilienceTestHarness(ScriptedHandler handler, Action<HttpResilienceOptions>? configure = null)
    {
        Handler = handler;
        Time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Logs = new CapturingLoggerProvider();

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(Logs).SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton<TimeProvider>(Time);
        if (configure is not null)
            services.Configure(configure);
        services.AddHttpClient(ClientName)
            .AddQuotesResilience()
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        _provider = services.BuildServiceProvider();
    }

    public ScriptedHandler Handler { get; }
    public FakeTimeProvider Time { get; }
    public CapturingLoggerProvider Logs { get; }

    public HttpClient CreateClient() =>
        _provider.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName);

    // Retry entries written by our own OnRetry callback (not Polly's built-in telemetry).
    public IReadOnlyList<CapturedLog> RetryLogs => Logs.Entries
        .Where(e => e.Category == HttpResilience.LoggerCategory && e.Message.StartsWith("HTTP retry"))
        .ToList();

    // Awaits a call while advancing virtual time in small steps, so backoff delays and
    // timeouts elapse. The iteration cap turns a hang into a clear failure.
    public async Task<T> RunAsync<T>(Func<Task<T>> call, int maxSteps = 600)
    {
        Task<T> task = call();
        for (int i = 0; i < maxSteps && !task.IsCompleted; i++)
        {
            Time.Advance(TimeSpan.FromMilliseconds(250));
            await Task.Delay(1);
        }
        if (!task.IsCompleted) throw new TimeoutException("Call did not finish in virtual time.");
        return await task;
    }

    public void Dispose() => _provider.Dispose();
}

// Plays back a script of outcomes, one per attempt; the last entry repeats.
internal sealed class ScriptedHandler : HttpMessageHandler
{
    private readonly Func<int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _next;
    private int _calls;

    public ScriptedHandler(Func<int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> next) =>
        _next = next;

    public int Calls => Volatile.Read(ref _calls);

    public static ScriptedHandler Statuses(params HttpStatusCode[] script) =>
        new((n, _, _) => Task.FromResult(new HttpResponseMessage(script[Math.Min(n, script.Length) - 1])));

    public static ScriptedHandler Throwing(Func<Exception> make) =>
        new((_, _, _) => throw make());

    public static ScriptedHandler Hanging() =>
        new(async (_, _, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        _next(Interlocked.Increment(ref _calls), request, cancellationToken);
}

internal sealed record CapturedLog(
    string Category,
    LogLevel Level,
    string Message,
    IReadOnlyDictionary<string, object?> State);

internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly List<CapturedLog> _entries = [];

    public IReadOnlyList<CapturedLog> Entries
    {
        get { lock (_entries) return _entries.ToList(); }
    }

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, this);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(string category, CapturingLoggerProvider owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var fields = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.ToDictionary(p => p.Key, p => p.Value)
                : new Dictionary<string, object?>();
            lock (owner._entries)
                owner._entries.Add(new CapturedLog(category, logLevel, formatter(state, exception), fields));
        }
    }
}
