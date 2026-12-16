using System.Net;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Polly.CircuitBreaker;
using QuotesApi.Extensions;
using Xunit;

namespace Quotes.Tests.Unit.Http;

// The circuit breaker's whole life, in virtual time (FakeTimeProvider): closed, open,
// rejecting without contacting the dependency, half-open, failed trial (re-open), successful
// trial (close), and recovery. Calls are POSTs, which are never retried, so each call is exactly
// one attempt and the numbers below are the breaker's, not the retry's.
//
// Calls are awaited directly, never through the harness's RunAsync: RunAsync advances virtual
// time by 250 ms while a call is pending, which can land AFTER the circuit opened and shift
// the break-duration boundaries these tests assert (a real, observed 1-in-50 flake). Here
// virtual time moves only through explicit Advance calls.
public sealed class CircuitBreakerLifecycleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeSpan BreakDuration = TimeSpan.FromSeconds(15);
    private const int MinimumThroughput = 4;

    private static HttpRequestMessage Get() => new(HttpMethod.Post, "https://dependency.test/resource");

    // A dependency that can be switched between healthy and failing.
    private sealed class Dependency
    {
        public volatile bool Healthy = true;
        public ScriptedHandler Handler { get; }

        public Dependency() => Handler = new ScriptedHandler((_, _, _) => Task.FromResult(
            new HttpResponseMessage(Healthy ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable)));
    }

    private static ResilienceTestHarness Harness(Dependency dependency) =>
        new(dependency.Handler, o =>
        {
            o.BreakerMinimumThroughput = MinimumThroughput;
            o.BreakerBreakDuration = BreakDuration;
        });

    private static async Task<HttpStatusCode> SendAsync(ResilienceTestHarness h, HttpClient client) =>
        (await client.SendAsync(Get(), Ct)).StatusCode;

    private static async Task OpenAsync(ResilienceTestHarness h, Dependency d, HttpClient client)
    {
        d.Healthy = false;
        for (int i = 0; i < MinimumThroughput; i++)
            (await SendAsync(h, client)).Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    private static int Count(ResilienceTestHarness h, string startsWith) =>
        h.Logs.Entries.Count(e => e.Category == HttpResilience.LoggerCategory && e.Message.StartsWith(startsWith));

    [Fact]
    public async Task Closed_WhileRequestsSucceed_NeverOpens()
    {
        var d = new Dependency();
        using var h = Harness(d);
        var client = h.CreateClient();

        for (int i = 0; i < 50; i++)
            (await SendAsync(h, client)).Should().Be(HttpStatusCode.OK);

        d.Handler.Calls.Should().Be(50);
        Count(h, "HTTP circuit").Should().Be(0);
    }

    [Fact]
    public async Task Open_FailuresReachMinimumThroughput_OpensOnce_AndRejectsWithoutContactingTheDependency()
    {
        var d = new Dependency();
        using var h = Harness(d);
        var client = h.CreateClient();

        // One failure short of the minimum throughput: still closed, still contacting it.
        d.Healthy = false;
        for (int i = 0; i < MinimumThroughput - 1; i++)
            (await SendAsync(h, client)).Should().Be(HttpStatusCode.ServiceUnavailable);
        Count(h, "HTTP circuit opened").Should().Be(0);

        // The failure that reaches it opens the circuit (the failing response is still returned).
        (await SendAsync(h, client)).Should().Be(HttpStatusCode.ServiceUnavailable);
        Count(h, "HTTP circuit opened").Should().Be(1);

        int contacted = d.Handler.Calls;
        for (int i = 0; i < 5; i++)
            await ((Func<Task>)(() => client.SendAsync(Get(), Ct))).Should().ThrowAsync<BrokenCircuitException>();
        d.Handler.Calls.Should().Be(contacted, "an open circuit must not reach the dependency");
        Count(h, "HTTP circuit opened").Should().Be(1);
    }

    [Fact]
    public async Task HalfOpen_AfterBreakDuration_OneTrialRequestReachesTheDependency()
    {
        var d = new Dependency();
        using var h = Harness(d);
        var client = h.CreateClient();
        await OpenAsync(h, d, client);
        int contacted = d.Handler.Calls;

        h.Time.Advance(BreakDuration - TimeSpan.FromMilliseconds(1));
        await ((Func<Task>)(() => client.SendAsync(Get(), Ct))).Should().ThrowAsync<BrokenCircuitException>(
            "one millisecond before the break duration ends it is still open");
        d.Handler.Calls.Should().Be(contacted);

        h.Time.Advance(TimeSpan.FromMilliseconds(2));
        d.Healthy = true;
        (await SendAsync(h, client)).Should().Be(HttpStatusCode.OK);

        d.Handler.Calls.Should().Be(contacted + 1, "exactly one trial request is let through");
        Count(h, "HTTP circuit half-open").Should().Be(1);
    }

    [Fact]
    public async Task HalfOpen_SuccessfulTrial_ClosesTheCircuit_AndFailuresAreCountedFromZeroAgain()
    {
        var d = new Dependency();
        using var h = Harness(d);
        var client = h.CreateClient();
        await OpenAsync(h, d, client);
        h.Time.Advance(BreakDuration + TimeSpan.FromMilliseconds(1));
        d.Healthy = true;

        (await SendAsync(h, client)).Should().Be(HttpStatusCode.OK); // the trial
        Count(h, "HTTP circuit closed").Should().Be(1);

        for (int i = 0; i < 10; i++)
            (await SendAsync(h, client)).Should().Be(HttpStatusCode.OK);

        // Closed means a single new failure does not reopen it: the old failures are forgotten.
        d.Healthy = false;
        (await SendAsync(h, client)).Should().Be(HttpStatusCode.ServiceUnavailable);
        (await SendAsync(h, client)).Should().Be(HttpStatusCode.ServiceUnavailable);
        Count(h, "HTTP circuit opened").Should().Be(1, "only the original opening");
    }

    [Fact]
    public async Task HalfOpen_FailedTrial_ReopensTheCircuit_AndRejectsDuringTheNewBreak()
    {
        var d = new Dependency();
        using var h = Harness(d);
        var client = h.CreateClient();
        await OpenAsync(h, d, client);
        h.Time.Advance(BreakDuration + TimeSpan.FromMilliseconds(1));

        // The dependency is still down: the trial fails and the failure is returned to the caller.
        (await SendAsync(h, client)).Should().Be(HttpStatusCode.ServiceUnavailable);
        Count(h, "HTTP circuit opened").Should().Be(2, "opened, then re-opened by the failed trial");
        Count(h, "HTTP circuit closed").Should().Be(0);
        int contacted = d.Handler.Calls;

        // A full break duration restarts from the failed trial, not from the first opening.
        h.Time.Advance(BreakDuration - TimeSpan.FromSeconds(1));
        await ((Func<Task>)(() => client.SendAsync(Get(), Ct))).Should().ThrowAsync<BrokenCircuitException>();
        d.Handler.Calls.Should().Be(contacted);
    }

    [Fact]
    public async Task Recovery_AfterAFailedTrial_TheNextTrialSucceedsOnceTheDependencyIsHealthy()
    {
        var d = new Dependency();
        using var h = Harness(d);
        var client = h.CreateClient();
        await OpenAsync(h, d, client);

        h.Time.Advance(BreakDuration + TimeSpan.FromMilliseconds(1));
        (await SendAsync(h, client)).Should().Be(HttpStatusCode.ServiceUnavailable); // failed trial -> re-open

        d.Healthy = true;
        h.Time.Advance(BreakDuration + TimeSpan.FromMilliseconds(1));
        (await SendAsync(h, client)).Should().Be(HttpStatusCode.OK); // second trial succeeds

        Count(h, "HTTP circuit half-open").Should().Be(2);
        Count(h, "HTTP circuit closed").Should().Be(1);
        (await SendAsync(h, client)).Should().Be(HttpStatusCode.OK);
        (await SendAsync(h, client)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Scope_TwoClientsFromTheSameName_ShareOneBreaker()
    {
        var d = new Dependency();
        using var h = Harness(d);
        var first = h.CreateClient();
        await OpenAsync(h, d, first);

        var second = h.CreateClient(); // a different HttpClient instance, same registration

        await ((Func<Task>)(() => second.SendAsync(Get(), Ct))).Should().ThrowAsync<BrokenCircuitException>();
    }

    [Fact]
    public async Task Scope_DifferentNamedClients_HaveIndependentBreakers()
    {
        var failing = new Dependency { Healthy = false };
        var healthy = new Dependency();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(time);
        services.Configure<QuotesApi.Services.HttpResilienceOptions>(o =>
        {
            o.BreakerMinimumThroughput = MinimumThroughput;
        });
        services.AddHttpClient("payments").AddQuotesResilience().ConfigurePrimaryHttpMessageHandler(() => failing.Handler);
        services.AddHttpClient("catalog").AddQuotesResilience().ConfigurePrimaryHttpMessageHandler(() => healthy.Handler);
        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IHttpClientFactory>();

        var payments = factory.CreateClient("payments");
        for (int i = 0; i < MinimumThroughput; i++)
            (await payments.SendAsync(Get(), Ct)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        await ((Func<Task>)(() => payments.SendAsync(Get(), Ct))).Should().ThrowAsync<BrokenCircuitException>();

        // "catalog" has its own breaker: an outage of one dependency does not cut off another.
        (await factory.CreateClient("catalog").SendAsync(Get(), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
