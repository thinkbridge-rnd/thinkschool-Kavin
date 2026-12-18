using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Polly.CircuitBreaker;
using Polly.Timeout;
using QuotesApi.Extensions;
using Xunit;

namespace Quotes.Tests.Unit.Http;

public class HttpResilienceTests
{
    private const string Url = "https://dependency.example/data";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpRequestMessage Get() => new(HttpMethod.Get, Url);

    [Fact]
    public void Settings_MatchTheAssessmentRequirements()
    {
        // Literal values on purpose: the behaviour tests exercise the pipeline, this one
        // pins the numbers the assessment asks for so a silent edit is caught.
        HttpResilience.MaxRetryAttempts.Should().Be(3);
        HttpResilience.BreakerFailureRatio.Should().Be(0.5);
        HttpResilience.BreakerSamplingDuration.Should().Be(TimeSpan.FromSeconds(30));
        HttpResilience.TotalTimeout.Should().Be(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Send_FailuresOlderThanSamplingDuration_AreNotCounted()
    {
        var handler = ScriptedHandler.Statuses(HttpStatusCode.ServiceUnavailable);
        using var h = new ResilienceTestHarness(handler);
        var client = h.CreateClient();
        Task<HttpResponseMessage> Post() =>
            h.RunAsync(() => client.SendAsync(new HttpRequestMessage(HttpMethod.Post, Url), Ct));

        for (int i = 0; i < 9; i++) await Post();   // 9 failed attempts: one short of the minimum
        h.Time.Advance(TimeSpan.FromSeconds(31));   // they fall out of the 30 s window
        await Post();                               // 1 in the window, not 10

        // Had the old failures still counted, that 10th failure would have opened the circuit.
        var probe = () => Post();
        await probe.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Send_ImmediateSuccess_MakesOneAttemptAndLogsNoRetry()
    {
        var handler = ScriptedHandler.Statuses(HttpStatusCode.OK);
        using var h = new ResilienceTestHarness(handler);

        var response = await h.RunAsync(() => h.CreateClient().SendAsync(Get(), Ct));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        handler.Calls.Should().Be(1);
        h.RetryLogs.Should().BeEmpty();
    }

    [Fact]
    public async Task Send_TransientFailuresThenSuccess_RetriesAndLogsEachRetry()
    {
        var handler = ScriptedHandler.Statuses(
            HttpStatusCode.ServiceUnavailable, HttpStatusCode.BadGateway, HttpStatusCode.OK);
        using var h = new ResilienceTestHarness(handler);

        var response = await h.RunAsync(() => h.CreateClient().SendAsync(Get(), Ct));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        handler.Calls.Should().Be(3);
        var logs = h.RetryLogs;
        logs.Should().HaveCount(2);
        logs.Should().OnlyContain(l => l.Level == LogLevel.Warning);

        // Structured fields, not just text: they are what a log query filters on.
        logs[0].State["Attempt"].Should().Be(1);
        logs[1].State["Attempt"].Should().Be(2);
        logs.Should().OnlyContain(l => (int)l.State["MaxAttempts"]! == 3);
        logs.Should().OnlyContain(l => (string)l.State["ClientName"]! == ResilienceTestHarness.ClientName);
        logs[0].State["Failure"].Should().Be("HTTP 503");
        logs[1].State["Failure"].Should().Be("HTTP 502");
        logs.Should().OnlyContain(l =>
            (double)l.State["DelayMs"]! > 0 && (double)l.State["DelayMs"]! <= 5000);

        // Visible in the test output so the real log lines can be captured as evidence.
        foreach (var entry in h.Logs.Entries.Where(e => e.Category == HttpResilience.LoggerCategory))
            TestContext.Current.TestOutputHelper?.WriteLine($"[{entry.Level}] {entry.Category}: {entry.Message}");
    }

    [Fact]
    public async Task Send_ThreeRetries_UsesJitteredDelaysThatGrowOnAverage()
    {
        // Polly's jittered exponential backoff is decorrelated: a single run is random and
        // not strictly increasing (observed: 200, 643, 781 ms). So one run can only show
        // that jitter is on; growth is checked on the average of many independent runs.
        // Each run gets its own harness so the circuit breaker never sees the failures.
        const int runs = 100;
        var samples = await Task.WhenAll(Enumerable.Range(0, runs).Select(async _ =>
        {
            using var h = new ResilienceTestHarness(ScriptedHandler.Statuses(HttpStatusCode.ServiceUnavailable));
            await h.RunAsync(() => h.CreateClient().SendAsync(Get(), Ct));
            return h.RetryLogs.Select(l => (double)l.State["DelayMs"]!).ToList();
        }));

        samples.Should().OnlyContain(d => d.Count == 3);
        samples.SelectMany(d => d).Should().OnlyContain(d => d > 0 && d <= 5000);
        var perRetry = Enumerable.Range(0, 3).Select(i => samples.Select(d => d[i]).ToList()).ToList();

        // Without jitter every run would give exactly 500, 1000, 2000 ms.
        perRetry[0].Distinct().Count().Should().BeGreaterThan(runs / 2);
        perRetry[0].Should().NotContain(500d);

        double first = perRetry[0].Average(), third = perRetry[2].Average();
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"mean delay over {runs} runs (ms): retry1={first:F0} retry2={perRetry[1].Average():F0} retry3={third:F0}");
        third.Should().BeGreaterThan(first * 1.2);
    }

    [Fact]
    public async Task Send_RetriesExhausted_ReturnsTheFinalFailureResponse()
    {
        var handler = ScriptedHandler.Statuses(HttpStatusCode.ServiceUnavailable);
        using var h = new ResilienceTestHarness(handler);

        var response = await h.RunAsync(() => h.CreateClient().SendAsync(Get(), Ct));

        // Not swallowed: the caller still gets the 503 and decides what to do.
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        handler.Calls.Should().Be(4); // 1 first attempt + 3 retries
        h.RetryLogs.Should().HaveCount(3);
    }

    [Fact]
    public async Task Send_NetworkExceptionsExhausted_PropagatesTheException()
    {
        var handler = ScriptedHandler.Throwing(() => new HttpRequestException("connection reset"));
        using var h = new ResilienceTestHarness(handler);

        var act = () => h.RunAsync(() => h.CreateClient().SendAsync(Get(), Ct));

        await act.Should().ThrowAsync<HttpRequestException>();
        handler.Calls.Should().Be(4);
        var last = h.RetryLogs.Last();
        last.State["Failure"].Should().Be(nameof(HttpRequestException));
        // The exception message is not logged: it can carry a host or URL.
        h.Logs.Entries.Should().NotContain(e => e.Message.Contains("connection reset"));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Send_PermanentClientError_IsNotRetried(HttpStatusCode status)
    {
        var handler = ScriptedHandler.Statuses(status);
        using var h = new ResilienceTestHarness(handler);

        var response = await h.RunAsync(() => h.CreateClient().SendAsync(Get(), Ct));

        response.StatusCode.Should().Be(status);
        handler.Calls.Should().Be(1);
        h.RetryLogs.Should().BeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task Send_OtherTransientStatuses_AreRetried(HttpStatusCode status)
    {
        var handler = ScriptedHandler.Statuses(status, HttpStatusCode.OK);
        using var h = new ResilienceTestHarness(handler);

        var response = await h.RunAsync(() => h.CreateClient().SendAsync(Get(), Ct));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        handler.Calls.Should().Be(2);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task Send_NonSafeMethodFails_IsNotRetried(string method)
    {
        var handler = ScriptedHandler.Statuses(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        using var h = new ResilienceTestHarness(handler);

        var response = await h.RunAsync(() =>
            h.CreateClient().SendAsync(new HttpRequestMessage(new HttpMethod(method), Url), Ct));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        handler.Calls.Should().Be(1);
        h.RetryLogs.Should().BeEmpty();
    }

    [Fact]
    public async Task Send_NonSafeMethodThrows_IsNotRetried()
    {
        var handler = ScriptedHandler.Throwing(() => new HttpRequestException("reset"));
        using var h = new ResilienceTestHarness(handler);

        var act = () => h.RunAsync(() =>
            h.CreateClient().SendAsync(new HttpRequestMessage(HttpMethod.Post, Url), Ct));

        await act.Should().ThrowAsync<HttpRequestException>();
        handler.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Send_RetryAfterWithinCap_IsUsedAsTheDelay()
    {
        var handler = new ScriptedHandler((n, _, _) =>
        {
            var response = new HttpResponseMessage(n == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK);
            if (n == 1) response.Headers.RetryAfter = new(TimeSpan.FromSeconds(2));
            return Task.FromResult(response);
        });
        using var h = new ResilienceTestHarness(handler);

        var response = await h.RunAsync(() => h.CreateClient().SendAsync(Get(), Ct));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        h.RetryLogs.Single().State["DelayMs"].Should().Be(2000d);
    }

    [Fact]
    public async Task Send_RetryAfterBeyondCap_ReturnsTheResponseWithoutWaiting()
    {
        var handler = new ScriptedHandler((_, _, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(60));
            return Task.FromResult(response);
        });
        using var h = new ResilienceTestHarness(handler);

        var response = await h.RunAsync(() => h.CreateClient().SendAsync(Get(), Ct));

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        handler.Calls.Should().Be(1);
        h.RetryLogs.Should().BeEmpty();
    }

    [Fact]
    public async Task Send_CallerCancelsDuringBackoff_StopsWithoutFurtherAttempts()
    {
        var handler = ScriptedHandler.Statuses(HttpStatusCode.ServiceUnavailable);
        using var h = new ResilienceTestHarness(handler);
        using var cts = new CancellationTokenSource();
        var client = h.CreateClient();

        var call = client.SendAsync(Get(), cts.Token);
        // The first attempt fails at once; the pipeline is now waiting out its backoff.
        while (handler.Calls < 1) await Task.Delay(1, Ct);
        cts.Cancel();

        var act = async () => await call;
        await act.Should().ThrowAsync<OperationCanceledException>();
        handler.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Send_AttemptsHang_TotalTimeoutBoundsTheWholeOperation()
    {
        var handler = ScriptedHandler.Hanging();
        using var h = new ResilienceTestHarness(handler);
        var start = h.Time.GetUtcNow();

        var act = () => h.RunAsync(() => h.CreateClient().SendAsync(Get(), Ct));

        await act.Should().ThrowAsync<TimeoutRejectedException>();
        var elapsed = h.Time.GetUtcNow() - start;
        // 3 s attempts plus backoff would run far past 10 s; the outer budget cuts it off.
        // Lower bound: the budget really was used. Upper bound: 11 s leaves room for the
        // 250 ms virtual steps and for the loop observing completion a step or two late
        // on a loaded CI machine, yet still fails if the 10 s budget were lost (20 s, or
        // per-attempt budgets, would exceed it).
        elapsed.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(10));
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(11));
        handler.Calls.Should().BeInRange(2, 4);
    }

    [Fact]
    public async Task Send_ConsecutiveFailures_OpensCircuitAtMinimumThroughputAndStopsSendingRequests()
    {
        var handler = ScriptedHandler.Statuses(HttpStatusCode.ServiceUnavailable);
        using var h = new ResilienceTestHarness(handler);
        var client = h.CreateClient();

        int calls = 0;
        BrokenCircuitException? broken = null;
        while (broken is null && calls < 10)
        {
            calls++;
            try { await h.RunAsync(() => client.SendAsync(Get(), Ct)); }
            catch (BrokenCircuitException ex) { broken = ex; }
        }

        broken.Should().NotBeNull("the circuit must open once enough attempts have failed");
        handler.Calls.Should().Be(10);
        h.Logs.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Message.StartsWith("HTTP circuit opened"));

        // While open, new calls fail fast and nothing reaches the dependency.
        int before = handler.Calls;
        var act = () => h.RunAsync(() => client.SendAsync(Get(), Ct));
        await act.Should().ThrowAsync<BrokenCircuitException>();
        handler.Calls.Should().Be(before);
    }

    [Theory]
    [InlineData(4, 6, false)] // 40% failures: below the 50% ratio
    [InlineData(5, 5, true)]  // exactly 50%: the ratio is met
    public async Task Send_FailureRatio_DecidesWhetherTheCircuitOpens(int failures, int successes, bool expectOpen)
    {
        // Alternate success/failure, then drain the rest. The breaker re-evaluates the
        // ratio when a failure is recorded, so the 5/5 case ends on a failure.
        var sequence = new List<HttpStatusCode>();
        for (int f = failures, s = successes; f > 0 || s > 0; f--, s--)
        {
            if (s > 0) sequence.Add(HttpStatusCode.OK);
            if (f > 0) sequence.Add(HttpStatusCode.ServiceUnavailable);
        }
        var handler = new ScriptedHandler((n, _, _) => Task.FromResult(
            new HttpResponseMessage(n <= sequence.Count ? sequence[n - 1] : HttpStatusCode.OK)));
        using var h = new ResilienceTestHarness(handler);
        var client = h.CreateClient();

        // POST is never retried, so each call is exactly one counted attempt.
        for (int i = 0; i < sequence.Count; i++)
            await h.RunAsync(() => client.SendAsync(new HttpRequestMessage(HttpMethod.Post, Url), Ct));

        var probe = () => h.RunAsync(() => client.SendAsync(new HttpRequestMessage(HttpMethod.Post, Url), Ct));
        if (expectOpen) await probe.Should().ThrowAsync<BrokenCircuitException>();
        else await probe.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Send_AfterBreakDuration_TrialRequestClosesTheCircuitOnSuccess()
    {
        bool healthy = false;
        var handler = new ScriptedHandler((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(healthy ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable)));
        using var h = new ResilienceTestHarness(handler);
        var client = h.CreateClient();
        for (int i = 0; i < 4; i++)
            try { await h.RunAsync(() => client.SendAsync(Get(), Ct)); } catch (BrokenCircuitException) { }

        h.Time.Advance(TimeSpan.FromSeconds(16)); // break duration is 15 s
        healthy = true;
        var response = await h.RunAsync(() => client.SendAsync(Get(), Ct));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        h.Logs.Entries.Should().Contain(e => e.Message.StartsWith("HTTP circuit closed"));
    }

    [Fact]
    public async Task Send_RetryLogs_NeverContainUrlSecretsOrHeaders()
    {
        var handler = ScriptedHandler.Statuses(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        using var h = new ResilienceTestHarness(handler);
        var request = new HttpRequestMessage(HttpMethod.Get, Url + "?api_key=URL-SECRET-123");
        request.Headers.Authorization = new("Bearer", "BEARER-SECRET-456");

        await h.RunAsync(() => h.CreateClient().SendAsync(request, Ct));

        string everything = string.Join('\n', h.Logs.Entries.Select(e =>
            e.Message + " " + string.Join(' ', e.State.Select(kv => $"{kv.Key}={kv.Value}"))));
        everything.Should().NotContain("URL-SECRET-123");
        everything.Should().NotContain("BEARER-SECRET-456");

        // .NET's own HttpClient logging (System.Net.Http.*) writes the host and path, with
        // the query and header values redacted; that is framework behaviour. Everything
        // this code and Polly add must not carry the URL at all.
        h.Logs.Entries
            .Where(e => !e.Category.StartsWith("System.Net.Http."))
            .Should().OnlyContain(e => !e.Message.Contains("dependency.example"));
        h.Logs.Entries.Should().NotContain(e => e.Category == "Polly");
    }
}
