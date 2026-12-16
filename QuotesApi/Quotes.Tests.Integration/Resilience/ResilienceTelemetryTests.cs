using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using QuotesApi.Extensions;
using Xunit;

namespace Quotes.Tests.Integration.Resilience;

// Telemetry of the running application, captured, not assumed:
//   logs    the Serilog events the app wrote (category QuotesApi.HttpResilience)
//   metrics what the app's MeterProvider exports (a test reader on the REAL provider)
//   traces  the outbound HTTP client spans on the app's TracerProvider
public sealed class ResilienceTelemetryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RetryLogs_FromTheRunningApp_HaveSafeStructuredFieldsOnly()
    {
        await using var h = await EntraNetworkHarness.StartAsync();
        h.Server.FailNext(2, HttpStatusCode.ServiceUnavailable);
        var token = h.CreateToken();

        using var response = await h.PostQuoteAsync(token, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var retries = h.ResilienceLogs.Where(e => EntraNetworkHarness.Prop(e, "Attempt") != "").ToList();
        Assert.Equal(2, retries.Count);
        foreach (var e in retries)
        {
            var delay = double.Parse(EntraNetworkHarness.Prop(e, "DelayMs"), System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(delay, 1, 100); // MaxRetryDelay is 100 ms in the fast test settings
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"[{e.Level}] {CapturingLogSink.CategoryOf(e)}: {e.RenderMessage()} | scope Uri={EntraNetworkHarness.Prop(e, "Uri")}");
        }

        // One record per retry: Polly's own logger is silenced, so nothing is duplicated.
        Assert.Equal(2, h.Factory.Logs.Events.Count(e => e.RenderMessage().Contains("retry", StringComparison.OrdinalIgnoreCase)
            && CapturingLogSink.CategoryOf(e) is "QuotesApi.HttpResilience" or "Polly"));

        // Nothing sensitive: not the token, not the signed-in subject's data, no URL or header.
        var all = string.Join("\n", h.Factory.Logs.Entries.Select(e => e.Text));
        Assert.DoesNotContain(token, all);
        Assert.DoesNotContain(token[..40], all);
        foreach (var e in h.ResilienceLogs)
        {
            var text = e.RenderMessage();
            Assert.DoesNotContain("127.0.0.1", text);
            Assert.DoesNotContain("Bearer", text);
            Assert.DoesNotContain("openid-configuration", text);
        }
    }

    [Fact]
    public async Task CircuitAndTimeoutEvents_AreLogged_AndFinalFailureIsNotSwallowed()
    {
        await using var h = await EntraNetworkHarness.StartAsync();
        var token = h.CreateToken();

        // A hung attempt: the attempt timeout fires and is logged, then the retry succeeds.
        h.Server.DelayNext(1, TimeSpan.FromSeconds(4));
        using (var slow = await h.PostQuoteAsync(token, Ct))
            Assert.Equal(HttpStatusCode.Created, slow.StatusCode);
        Assert.Contains(h.ResilienceLogs, e => e.MessageTemplate.Text.StartsWith("HTTP attempt timeout of {TimeoutMs} ms")
            && EntraNetworkHarness.Prop(e, "TimeoutMs") == "500" && EntraNetworkHarness.Prop(e, "ClientName") == EntraMetadataHttpClient.Name);

        // Persistent failure: the circuit opens and the failure reaches the caller (not 201).
        // A fresh host, so the first (cached) success above does not hide the outage.
        await using var outage = await EntraNetworkHarness.StartAsync();
        outage.Server.FailAlways(HttpStatusCode.ServiceUnavailable);
        using var failed = await outage.PostQuoteAsync(outage.CreateToken(), Ct);
        TestContext.Current.TestOutputHelper?.WriteLine($"final status during outage: {(int)failed.StatusCode}");
        Assert.False(failed.IsSuccessStatusCode);
        Assert.Contains(outage.ResilienceLogs, e => e.MessageTemplate.Text.StartsWith("HTTP circuit opened for client")
            && EntraNetworkHarness.Prop(e, "ClientName") == EntraMetadataHttpClient.Name);
        Assert.Equal(3, outage.ResilienceLogs.Count(e => EntraNetworkHarness.Prop(e, "Attempt") != ""));
    }

    [Fact]
    public async Task PollyMetrics_AreExportedByTheAppsMeterProvider()
    {
        // Polly's meter is process-wide, so the counters of every host running in this test
        // process (xUnit runs test classes in parallel) arrive at every MeterProvider. Exact
        // counts are therefore taken from a client with a name no other test uses; the app's
        // own "entra-metadata" pipeline is checked only for its presence.
        string probe = $"metrics-probe-{Guid.NewGuid():N}";
        var exporter = new CollectingMetricExporter();
        await using var h = await EntraNetworkHarness.StartAsync(extraServices: (services, server) =>
        {
            services.ConfigureOpenTelemetryMeterProvider(metrics =>
                metrics.AddReader(new BaseExportingMetricReader(exporter)));
            services.AddHttpClient(probe).AddQuotesResilience().ConfigurePrimaryHttpMessageHandler(server.PinnedHandler);
        });
        var client = h.Factory.Services.GetRequiredService<IHttpClientFactory>().CreateClient(probe);
        var meters = h.Factory.Services.GetRequiredService<MeterProvider>();

        // Two transient failures, then success: two retries.
        h.Server.FailNext(2, HttpStatusCode.ServiceUnavailable);
        using (var ok = await client.GetAsync(new Uri(h.Server.BaseAddress, "/resource"), Ct))
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.True(meters.ForceFlush(10_000));
        Assert.Equal(2, exporter.Count(probe, "OnRetry"));
        Assert.Equal(0, exporter.Count(probe, "OnCircuitOpened"));

        // Then an outage: the circuit opens.
        h.Server.FailAlways(HttpStatusCode.ServiceUnavailable);
        try { using var _ = await client.GetAsync(new Uri(h.Server.BaseAddress, "/resource"), Ct); }
        catch (Polly.CircuitBreaker.BrokenCircuitException) { /* expected once it is open */ }
        Assert.True(meters.ForceFlush(10_000));
        Assert.Equal(1, exporter.Count(probe, "OnCircuitOpened"));

        foreach (var (key, count) in exporter.Snapshot().Where(p => p.Key.StartsWith(probe)).OrderBy(p => p.Key))
            TestContext.Current.TestOutputHelper?.WriteLine($"resilience.polly.strategy.events  {key.Replace(probe, "<probe>")}  count={count}");

        // The app's real Entra pipeline is part of the same exported stream (its name appears;
        // no count is asserted for it because other hosts in this process feed the same meter).
        using var auth = await h.PostQuoteAsync(h.CreateToken(), Ct);
        Assert.True(meters.ForceFlush(10_000));
        Assert.Contains(exporter.PipelineNames, n => n.Contains(EntraMetadataHttpClient.Name));
    }

    [Fact]
    public async Task OutboundHttpSpans_ShowEveryAttemptAgainstTheMetadataEndpoint()
    {
        await using var h = await EntraNetworkHarness.StartAsync(collectSpans: true);
        h.Server.FailNext(2, HttpStatusCode.ServiceUnavailable);
        var traceId = ActivityTraceId.CreateRandom();
        var traceparent = $"00-{traceId}-{ActivitySpanId.CreateRandom()}-01";

        using var response = await h.PostQuoteAsync(h.CreateToken(), Ct, traceparent);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var spans = await h.Factory.Spans.WaitForServerSpanAsync(traceId, Ct);
        var clientSpans = spans.Where(s => s.Kind == ActivityKind.Client).ToList();
        var discovery = clientSpans
            .Where(s => ((string?)s.GetTagItem("url.full") ?? "").Contains("openid-configuration"))
            .OrderBy(s => s.StartTimeUtc).ToList();

        foreach (var s in clientSpans.OrderBy(s => s.StartTimeUtc))
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"span {s.OperationName} kind={s.Kind} status={s.GetTagItem("http.response.status_code")} " +
                $"target={s.GetTagItem("server.address")}:{s.GetTagItem("server.port")} duration={s.Duration.TotalMilliseconds:0.0} ms");

        // One client span per attempt: 503, 503, then 200.
        Assert.Equal(["503", "503", "200"], discovery.Select(s => Convert.ToString(s.GetTagItem("http.response.status_code"))));
        Assert.Contains(clientSpans, s => ((string?)s.GetTagItem("url.full") ?? "").Contains("/discovery/v2.0/keys"));
        // The instrumentation records no headers: the Authorization value is nowhere in the tags.
        Assert.All(clientSpans, s => Assert.DoesNotContain("Bearer",
            string.Join(" ", s.TagObjects.Select(t => Convert.ToString(t.Value)))));
    }

    private sealed class CollectingMetricExporter : BaseExporter<Metric>
    {
        // "pipeline.name|event.name" -> cumulative count (cumulative temporality: the latest
        // export replaces the previous one).
        private readonly ConcurrentDictionary<string, long> _events = new();
        public ConcurrentBag<string> PipelineNames { get; } = [];

        public IReadOnlyDictionary<string, long> Snapshot() => _events.ToDictionary(p => p.Key, p => p.Value);

        public long Count(string pipelineContains, string eventName) =>
            _events.Where(p => p.Key.Contains(pipelineContains) && p.Key.EndsWith("|" + eventName)).Sum(p => p.Value);

        public override ExportResult Export(in Batch<Metric> batch)
        {
            foreach (var metric in batch)
            {
                if (metric.Name != "resilience.polly.strategy.events") continue;
                foreach (ref readonly var point in metric.GetMetricPoints())
                {
                    string pipeline = "", eventName = "", strategy = "";
                    foreach (var tag in point.Tags)
                    {
                        if (tag.Key == "pipeline.name") pipeline = Convert.ToString(tag.Value) ?? "";
                        if (tag.Key == "event.name") eventName = Convert.ToString(tag.Value) ?? "";
                        if (tag.Key == "strategy.name") strategy = Convert.ToString(tag.Value) ?? "";
                    }
                    PipelineNames.Add(pipeline);
                    _events[$"{pipeline}/{strategy}|{eventName}"] = point.GetSumLong();
                }
            }
            return ExportResult.Success;
        }
    }
}
