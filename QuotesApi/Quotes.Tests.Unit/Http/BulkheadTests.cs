using System.Net;
using FluentAssertions;
using Polly.RateLimiting;
using Polly.Timeout;
using QuotesApi.Extensions;
using Xunit;

namespace Quotes.Tests.Unit.Http;

// The bulkhead (concurrency limiter) of the resilience pipeline. The handler at the bottom of
// the stack is held open with a gate, so "in flight" is exactly what the test says it is.
// Time is virtual (FakeTimeProvider) and only moves where a test advances it.
public sealed class BulkheadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpRequestMessage Get() => new(HttpMethod.Get, "https://dependency.test/resource");
    private static HttpRequestMessage Post() => new(HttpMethod.Post, "https://dependency.test/resource");

    // Every call waits on the gate (or its own cancellation) and then succeeds.
    private static ScriptedHandler Gated(TaskCompletionSource gate) =>
        new(async (_, _, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

    private static TaskCompletionSource NewGate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Bounded wait for a state the test itself caused; fails clearly instead of hanging.
    private static async Task WaitForCallsAsync(ScriptedHandler handler, int calls)
    {
        for (int i = 0; i < 5000 && handler.Calls < calls; i++)
            await Task.Delay(1, Ct);
        handler.Calls.Should().BeGreaterThanOrEqualTo(calls);
    }

    private static int Count(ResilienceTestHarness h, string startsWith) =>
        h.Logs.Entries.Count(e => e.Category == HttpResilience.LoggerCategory && e.Message.StartsWith(startsWith));

    [Fact]
    public async Task Send_MoreConcurrentCallsThanPermits_OnlyThePermitLimitReachesTheDependency()
    {
        // Arrange: the real defaults (10 permits, no queue) and 25 simultaneous calls.
        var gate = NewGate();
        var handler = Gated(gate);
        using var h = new ResilienceTestHarness(handler);
        var client = h.CreateClient();

        // Act
        var calls = Enumerable.Range(0, 25).Select(_ => client.SendAsync(Post(), Ct)).ToList();
        await WaitForCallsAsync(handler, 10);

        // Assert: 15 were rejected at once (their tasks are already faulted); 10 are in flight.
        var rejected = calls.Where(c => c.IsFaulted).ToList();
        rejected.Should().HaveCount(15);
        foreach (var call in rejected)
            (await Record.ExceptionAsync(() => call)).Should().BeOfType<RateLimiterRejectedException>();
        handler.Calls.Should().Be(10, "the dependency never sees more than the permit limit");
        Count(h, "HTTP bulkhead rejected").Should().Be(15);

        gate.SetResult();
        var completed = calls.Where(c => !c.IsFaulted).ToList();
        (await Task.WhenAll(completed)).Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);
    }

    [Fact]
    public async Task Send_CapacityExhausted_RejectsImmediatelyWithoutWaiting()
    {
        var gate = NewGate();
        var handler = Gated(gate);
        using var h = new ResilienceTestHarness(handler, o => o.BulkheadPermitLimit = 1);
        var client = h.CreateClient();
        var first = client.SendAsync(Post(), Ct);
        await WaitForCallsAsync(handler, 1);

        // No virtual time is advanced and the gate stays shut: only an immediate rejection can finish.
        var second = client.SendAsync(Post(), Ct);

        second.IsCompleted.Should().BeTrue("a full bulkhead with no queue must not make the caller wait");
        (await Record.ExceptionAsync(() => second)).Should().BeOfType<RateLimiterRejectedException>();

        gate.SetResult();
        (await first).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Send_AfterACallCompletes_ItsPermitIsReleased()
    {
        var gate = NewGate();
        var handler = Gated(gate);
        using var h = new ResilienceTestHarness(handler, o => o.BulkheadPermitLimit = 1);
        var client = h.CreateClient();
        var first = client.SendAsync(Post(), Ct);
        await WaitForCallsAsync(handler, 1);
        (await Record.ExceptionAsync(() => client.SendAsync(Post(), Ct))).Should().BeOfType<RateLimiterRejectedException>();

        gate.SetResult();
        (await first).StatusCode.Should().Be(HttpStatusCode.OK);
        var next = await client.SendAsync(Post(), Ct);

        next.StatusCode.Should().Be(HttpStatusCode.OK);
        handler.Calls.Should().Be(2);
    }

    [Fact]
    public async Task Send_AfterACallFails_ItsPermitIsReleased()
    {
        var handler = new ScriptedHandler((n, _, _) => n == 1
            ? throw new HttpRequestException("boom")
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        using var h = new ResilienceTestHarness(handler, o => o.BulkheadPermitLimit = 1);
        var client = h.CreateClient();

        await ((Func<Task>)(() => client.SendAsync(Post(), Ct))).Should().ThrowAsync<HttpRequestException>();
        var next = await client.SendAsync(Post(), Ct);

        next.StatusCode.Should().Be(HttpStatusCode.OK, "a failed call must give its slot back");
    }

    [Fact]
    public async Task Send_AfterACallIsCancelled_ItsPermitIsReleased()
    {
        var gate = NewGate();
        var handler = Gated(gate);
        using var h = new ResilienceTestHarness(handler, o => o.BulkheadPermitLimit = 1);
        var client = h.CreateClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var cancelled = client.SendAsync(Post(), cts.Token);
        await WaitForCallsAsync(handler, 1);

        cts.Cancel();
        await ((Func<Task>)(() => cancelled)).Should().ThrowAsync<OperationCanceledException>();
        gate.SetResult();
        var next = await client.SendAsync(Post(), Ct);

        next.StatusCode.Should().Be(HttpStatusCode.OK, "a cancelled call must give its slot back");
    }

    [Fact]
    public async Task Send_AfterACallTimesOut_ItsPermitIsReleased()
    {
        // The first attempt hangs until the total timeout cancels it; later ones succeed.
        var handler = new ScriptedHandler(async (n, _, ct) =>
        {
            if (n == 1) await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var h = new ResilienceTestHarness(handler, o => o.BulkheadPermitLimit = 1);
        var client = h.CreateClient();

        await ((Func<Task>)(() => h.RunAsync(() => client.SendAsync(Post(), Ct))))
            .Should().ThrowAsync<TimeoutRejectedException>();
        var next = await client.SendAsync(Post(), Ct);

        next.StatusCode.Should().Be(HttpStatusCode.OK, "a timed-out call must give its slot back");
    }

    [Fact]
    public async Task Send_RejectedCalls_AreNeitherRetriedNorCountedByTheCircuitBreaker()
    {
        // Arrange: a breaker that would open after 4 failed samples, one slot held open.
        var gate = NewGate();
        var handler = Gated(gate);
        using var h = new ResilienceTestHarness(handler, o =>
        {
            o.BulkheadPermitLimit = 1;
            o.BreakerMinimumThroughput = 4;
        });
        var client = h.CreateClient();
        var held = client.SendAsync(Get(), Ct);
        await WaitForCallsAsync(handler, 1);

        // Act: 12 GETs (a retryable method) hit the full bulkhead.
        for (int i = 0; i < 12; i++)
            (await Record.ExceptionAsync(() => client.SendAsync(Get(), Ct))).Should().BeOfType<RateLimiterRejectedException>();

        // Assert: no retry, no breaker activity. Had rejections counted as failures, the
        // 4-sample minimum was passed three times over and the circuit would be open.
        handler.Calls.Should().Be(1);
        h.RetryLogs.Should().BeEmpty();
        Count(h, "HTTP circuit").Should().Be(0);

        gate.SetResult();
        (await held).StatusCode.Should().Be(HttpStatusCode.OK);
        var next = await Record.ExceptionAsync(() => client.SendAsync(Get(), Ct));
        next.Should().BeNull("the circuit is still closed, so the call reaches the dependency");
        handler.Calls.Should().Be(2);
    }

    [Fact]
    public async Task Send_CallWaitingOutARetryBackoff_StillHoldsItsPermit()
    {
        // Design decision made visible: one slot per CALL, held across retries and backoff waits.
        var handler = ScriptedHandler.Statuses(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        using var h = new ResilienceTestHarness(handler, o => o.BulkheadPermitLimit = 1);
        var client = h.CreateClient();

        // Started directly, so virtual time does not move until the test advances it: attempt 1
        // fails at once and the call then waits out its backoff.
        var first = client.SendAsync(Get(), Ct);
        await WaitForCallsAsync(handler, 1);
        var second = await Record.ExceptionAsync(() => client.SendAsync(Get(), Ct));

        second.Should().BeOfType<RateLimiterRejectedException>();
        (await h.RunAsync(() => first)).StatusCode.Should().Be(HttpStatusCode.OK);
        h.RetryLogs.Should().HaveCount(1);
    }
}
