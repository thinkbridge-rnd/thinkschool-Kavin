using System.Net;
using FluentAssertions;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Timeout;
using QuotesApi.Extensions;
using Xunit;

namespace Quotes.Tests.Unit.Http;

// Each scenario runs the real pipeline and prints the log lines it actually produced, stamped
// under the step that produced them (steps carry virtual time), to the test output (run with --logger "console;verbosity=detailed").
// The assertions pin the ORDER of those lines, so the printed evidence cannot drift from behaviour.
public sealed class ResilienceEvidenceTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeSpan BreakDuration = TimeSpan.FromSeconds(15);

    private static HttpRequestMessage Req(HttpMethod m) => new(m, "https://dependency.test/resource");

    // Prints only the pipeline's own log lines that appeared since the previous call.
    private sealed class Trace(ResilienceTestHarness h, ITestOutputHelper output)
    {
        private int _printed;

        public void Step(string text)
        {
            output.WriteLine($"[{h.Time.GetUtcNow():HH:mm:ss.fff}] -- {text}");
            var entries = h.Logs.Entries.Where(e => e.Category == HttpResilience.LoggerCategory).ToList();
            for (; _printed < entries.Count; _printed++)
                output.WriteLine($"               log> {entries[_printed].Level,-11} {entries[_printed].Message}");
        }

        public IReadOnlyList<string> Messages => h.Logs.Entries
            .Where(e => e.Category == HttpResilience.LoggerCategory).Select(e => e.Message).ToList();
    }

    [Fact]
    public async Task CircuitBreaker_SustainedFailures_OpenThenHalfOpenThenClosed()
    {
        bool healthy = true;
        var handler = new ScriptedHandler((_, _, _) => Task.FromResult(
            new HttpResponseMessage(healthy ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable)));
        using var h = new ResilienceTestHarness(handler, o =>
        {
            o.BreakerMinimumThroughput = 4;
            o.BreakerBreakDuration = BreakDuration;
        });
        var trace = new Trace(h, output);
        var client = h.CreateClient();

        (await client.SendAsync(Req(HttpMethod.Post), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        trace.Step("CLOSED: healthy dependency, call returns 200");

        healthy = false;
        // 1 success + 3 failures = the minimum throughput of 4 samples at a 75% failure ratio.
        for (int i = 1; i <= 3; i++)
        {
            (await client.SendAsync(Req(HttpMethod.Post), Ct)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            trace.Step($"failing call {i} of 3 returns 503 (dependency contacted: {handler.Calls} times)");
        }

        int contacted = handler.Calls;
        for (int i = 1; i <= 3; i++)
        {
            await ((Func<Task>)(() => client.SendAsync(Req(HttpMethod.Post), Ct))).Should().ThrowAsync<BrokenCircuitException>();
            trace.Step($"OPEN: call rejected with BrokenCircuitException, dependency contacted: {handler.Calls} times");
        }
        handler.Calls.Should().Be(contacted);

        h.Time.Advance(BreakDuration + TimeSpan.FromMilliseconds(1));
        healthy = true;
        trace.Step("break duration elapsed; dependency has recovered");
        (await client.SendAsync(Req(HttpMethod.Post), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        trace.Step("trial call returns 200");
        (await client.SendAsync(Req(HttpMethod.Post), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        trace.Step("CLOSED again: normal traffic resumes");

        trace.Messages.Where(m => m.StartsWith("HTTP circuit")).Should().ContainInOrder(
            "HTTP circuit opened for client test-client for 15 s",
            "HTTP circuit half-open for client test-client: sending a trial request",
            "HTTP circuit closed for client test-client");
    }

    [Fact]
    public async Task Retry_TwoTransientFailuresThenSuccess_RetriesTwiceAndLogsEachJitteredDelay()
    {
        var handler = ScriptedHandler.Statuses(
            HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        using var h = new ResilienceTestHarness(handler);
        var trace = new Trace(h, output);

        var response = await h.RunAsync(() => h.CreateClient().SendAsync(Req(HttpMethod.Get), Ct));

        trace.Step($"GET returned {(int)response.StatusCode} after {handler.Calls} attempts");
        h.RetryLogs.Should().HaveCount(2);
        handler.Calls.Should().Be(3);
    }

    [Fact]
    public async Task Timeout_HangingDependency_AttemptTimeoutsThenTotalTimeout()
    {
        var handler = ScriptedHandler.Hanging();
        using var h = new ResilienceTestHarness(handler);
        var trace = new Trace(h, output);

        var act = () => h.RunAsync(() => h.CreateClient().SendAsync(Req(HttpMethod.Get), Ct));

        await act.Should().ThrowAsync<TimeoutRejectedException>();
        trace.Step($"GET failed with TimeoutRejectedException after {handler.Calls} attempts");
        trace.Messages.Should().Contain(m => m.StartsWith("HTTP attempt timeout of 3000 ms"));
        trace.Messages.Should().Contain(m => m.StartsWith("HTTP total timeout of 10000 ms"));
    }

    [Fact]
    public async Task Bulkhead_SlotsExhausted_ExtraCallsAreRejectedAndSlotsFreeAgain()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new ScriptedHandler(async (_, _, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var h = new ResilienceTestHarness(handler, o => o.BulkheadPermitLimit = 3);
        var trace = new Trace(h, output);
        var client = h.CreateClient();

        var inFlight = Enumerable.Range(0, 3).Select(_ => client.SendAsync(Req(HttpMethod.Get), Ct)).ToList();
        for (int i = 0; i < 5000 && handler.Calls < 3; i++) await Task.Delay(1, Ct);
        trace.Step($"3 of 3 slots in use, dependency contacted: {handler.Calls} times");

        for (int i = 1; i <= 2; i++)
        {
            var ex = await Record.ExceptionAsync(() => client.SendAsync(Req(HttpMethod.Get), Ct));
            ex.Should().BeOfType<RateLimiterRejectedException>();
            trace.Step($"extra call {i} rejected immediately with {ex!.GetType().Name}, dependency contacted: {handler.Calls} times");
        }

        gate.SetResult();
        await Task.WhenAll(inFlight);
        trace.Step("in-flight calls completed, slots released");
        (await client.SendAsync(Req(HttpMethod.Get), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        trace.Step("a new call is accepted again");

        trace.Messages.Count(m => m.StartsWith("HTTP bulkhead rejected")).Should().Be(2);
        handler.Calls.Should().Be(4);
    }
}
