using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Azure;
using Azure.Identity;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry.Logs;
using QuotesApi.Extensions;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.Integration;

// Azure Monitor export, wired through the real Program with a fake Key Vault client and a
// connection string whose ingestion endpoint is a closed loopback port: nothing is sent to
// Azure. The real Application Insights run is documented in Day4/piece6/README.md.
public sealed class AzureMonitorTests
{
    private const string VaultUri = "https://kv-tests.vault.azure.net/";
    private const string SecretName = "appinsights-connection-string";
    private const string HttpClientSource = "System.Net.Http";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Startup_EnabledIsNotTrue_NeverReadsTheSecretAndHasNoLoggerProviders()
    {
        // Arrange: vault settings present, but ApplicationInsights:Enabled is not true.
        var secrets = FakeSecretClient.Returning(FakeConnectionString());
        await using var factory = new QuotesApiFactory
        {
            SecretClient = secrets,
            ApplicationInsightsSettings = new Dictionary<string, string?>
            {
                [AzureMonitorExtensions.KeyVaultUriSetting] = VaultUri,
                [AzureMonitorExtensions.SecretNameSetting] = SecretName
            }
        };

        // Act
        using var client = await factory.CreateAuthenticatedClientAsync(Ct);
        using var response = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Off by default."), Ct);

        // Assert: Serilog still logs, but nothing reaches any other logging provider.
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Empty(secrets.RequestedNames);
        Assert.Empty(factory.Services.GetServices<ILoggerProvider>());
        Assert.NotEmpty(factory.Logs.Events);
    }

    [Fact]
    public async Task Startup_Enabled_ReadsOnlyTheNamedSecretAndUsesFullSamplingByDefault()
    {
        // Arrange
        var connectionString = FakeConnectionString();
        var secrets = FakeSecretClient.Returning(connectionString);
        await using var factory = EnabledFactory(secrets);

        // Act
        using var client = factory.CreateClient();
        var options = factory.Services.GetRequiredService<IOptionsMonitor<AzureMonitorOptions>>().CurrentValue;

        // Assert: one direct read, by name (the fake fails any attempt to list the vault).
        Assert.Equal([SecretName], secrets.RequestedNames);
        Assert.Equal(connectionString, options.ConnectionString);
        Assert.Equal(1.0F, options.SamplingRatio);
        Assert.Null(options.TracesPerSecond);
        Assert.False(options.EnableLiveMetrics);
        Assert.True(options.DisableOfflineStorage);

        // ClearProviders ran before UseAzureMonitor: OpenTelemetry's is the only provider.
        Assert.IsType<OpenTelemetryLoggerProvider>(Assert.Single(factory.Services.GetServices<ILoggerProvider>()));
    }

    [Fact]
    public async Task Startup_SamplingConfigured_PassesBothValuesToAzureMonitor()
    {
        // Arrange
        await using var factory = EnabledFactory(FakeSecretClient.Returning(FakeConnectionString()), new()
        {
            [AzureMonitorExtensions.SamplingRatioSetting] = "0.25",
            [AzureMonitorExtensions.TracesPerSecondSetting] = "2"
        });

        // Act
        using var client = factory.CreateClient();
        var options = factory.Services.GetRequiredService<IOptionsMonitor<AzureMonitorOptions>>().CurrentValue;

        // Assert
        Assert.Equal(0.25F, options.SamplingRatio);
        Assert.Equal(2.0, options.TracesPerSecond);
    }

    [Theory]
    [InlineData("forbidden")]
    [InlineData("no-sign-in")]
    [InlineData("not-a-connection-string")]
    [InlineData("segment-without-equals")]
    [InlineData("blank")]
    public async Task Startup_SecretCannotBeUsed_FailsNamingTheSecretButNeverItsValue(string problem)
    {
        // Arrange
        const string wrongValue = "wrong-secret-value-1234";
        var secrets = problem switch
        {
            "forbidden" => FakeSecretClient.Throwing(new RequestFailedException(
                403, "Caller is not authorized to perform action on resource.", "Forbidden", null)),
            "no-sign-in" => FakeSecretClient.Throwing(new CredentialUnavailableException("Azure CLI not signed in.")),
            "not-a-connection-string" => FakeSecretClient.Returning(wrongValue),
            // Without the API's own check, the distro's parser error would quote this segment.
            "segment-without-equals" => FakeSecretClient.Returning($"InstrumentationKey={Guid.Empty};{wrongValue}"),
            _ => FakeSecretClient.Returning("   ")
        };
        await using var factory = EnabledFactory(secrets);

        // Act
        var failure = Record.Exception(() => factory.CreateClient());

        // Assert
        Assert.NotNull(failure);
        Assert.Contains(Chain(failure), e => e is InvalidOperationException && e.Message.Contains($"'{SecretName}'"));
        Assert.DoesNotContain(wrongValue, failure.ToString());
    }

    [Theory]
    [InlineData(AzureMonitorExtensions.KeyVaultUriSetting, "")]
    [InlineData(AzureMonitorExtensions.KeyVaultUriSetting, "http://kv-tests.vault.azure.net/")]
    [InlineData(AzureMonitorExtensions.KeyVaultUriSetting, "https://user:vault-password@kv-tests.vault.azure.net/")]
    [InlineData(AzureMonitorExtensions.SecretNameSetting, "not a secret name")]
    [InlineData(AzureMonitorExtensions.SamplingRatioSetting, "1.5")]
    [InlineData(AzureMonitorExtensions.SamplingRatioSetting, "NaN")]
    [InlineData(AzureMonitorExtensions.TracesPerSecondSetting, "0")]
    public async Task Startup_InvalidSetting_FailsNamingTheSettingBeforeReadingTheSecret(string setting, string value)
    {
        // Arrange
        var secrets = FakeSecretClient.Returning(FakeConnectionString());
        await using var factory = EnabledFactory(secrets, new() { [setting] = value });

        // Act
        var failure = Record.Exception(() => factory.CreateClient());

        // Assert
        Assert.NotNull(failure);
        Assert.Contains(Chain(failure), e => e is InvalidOperationException && e.Message.Contains(setting));
        Assert.DoesNotContain("vault-password", failure.ToString());
        Assert.Empty(secrets.RequestedNames);
    }

    [Fact]
    public async Task CreateQuote_Enabled_EachSerilogEventReachesOpenTelemetryOnceWithTheRequestSpan()
    {
        // Arrange
        await using var factory = EnabledFactory(FakeSecretClient.Returning(FakeConnectionString()), collectSpans: true);
        using var client = await factory.CreateAuthenticatedClientAsync(Ct);
        var traceId = ActivityTraceId.CreateRandom();

        // Act
        using var response = await PostQuoteAsync(client, traceId);
        var spans = await factory.Spans.WaitForServerSpanAsync(traceId, Ct);

        // Assert: what Serilog kept for this request is exactly what OpenTelemetry received.
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var server = Assert.Single(spans, s => s.Kind == ActivityKind.Server);
        var serilog = factory.Logs.Events.Where(e => e.TraceId == traceId).ToList();
        var forwarded = factory.LogRecords.Entries.Where(e => e.TraceId == traceId).ToList();
        Assert.NotEmpty(serilog);
        Assert.Equal(serilog.Count, forwarded.Count);

        // The request completion event carries the request span, so Application Insights
        // shows it under the request's operation.
        var completion = Assert.Single(forwarded, e => e.Text.Contains("responded 201"));
        Assert.Equal(server.SpanId, completion.SpanId);
    }

    [Fact]
    public async Task Requests_EnabledWithOtlp_EveryTraceRecordedOnceAndOtlpStillExports()
    {
        // Arrange: Azure Monitor and the OTLP (Jaeger) exporter together.
        using var collector = new BrokenCollector();
        var factory = EnabledFactory(FakeSecretClient.Returning(FakeConnectionString()), collectSpans: true,
            otlpEndpoint: $"http://127.0.0.1:{collector.Port}");
        // Well above the distro's default rate limit of 5 traces per second.
        var traceIds = Enumerable.Range(0, 20).Select(_ => ActivityTraceId.CreateRandom()).ToList();

        try
        {
            using var client = await factory.CreateAuthenticatedClientAsync(Ct);

            // Act
            foreach (var traceId in traceIds)
            {
                using var response = await PostQuoteAsync(client, traceId);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            }

            ActivityTraceId outboundTrace;
            using (var parent = TelemetryExtensions.ActivitySource.StartActivity("test.outbound_call"))
            {
                Assert.NotNull(parent);
                outboundTrace = parent.TraceId;
                using var http = new HttpClient();
                // The collector drops the connection; only the span matters here.
                await Record.ExceptionAsync(() => http.GetAsync($"http://127.0.0.1:{collector.Port}/", Ct));
            }

            // Assert: full sampling, and no duplicate server or HttpClient spans although
            // both the API and the distro add that instrumentation.
            foreach (var traceId in traceIds)
            {
                var spans = await factory.Spans.WaitForServerSpanAsync(traceId, Ct);
                Assert.Single(spans, s => s.Kind == ActivityKind.Server);
            }

            var outbound = await factory.Spans.WaitForAsync(outboundTrace,
                s => s.Any(span => span.Source.Name == HttpClientSource), Ct);
            Assert.Single(outbound, s => s.Source.Name == HttpClientSource);
        }
        finally
        {
            await factory.DisposeAsync();
        }

        // The OTLP exporter still tried to export when the host flushed on shutdown.
        await collector.FirstConnection.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    // ---- Connection string from the environment (Azure Container Apps, no Key Vault) ----

    [Fact]
    public async Task Startup_EnvironmentSource_UsesTheVariableAndNeverTouchesKeyVault()
    {
        // Arrange: no vault settings at all, the connection string comes from the variable.
        var connectionString = FakeConnectionString();
        var secrets = FakeSecretClient.Returning("must-never-be-read");
        await using var factory = EnvironmentFactory(secrets, connectionString);

        // Act
        using var client = factory.CreateClient();
        var options = factory.Services.GetRequiredService<IOptionsMonitor<AzureMonitorOptions>>().CurrentValue;

        // Assert: same sampling, Live Metrics and offline-storage rules as the Key Vault source.
        Assert.Empty(secrets.RequestedNames);
        Assert.Equal(connectionString, options.ConnectionString);
        Assert.Equal(1.0F, options.SamplingRatio);
        Assert.Null(options.TracesPerSecond);
        Assert.False(options.EnableLiveMetrics);
        Assert.True(options.DisableOfflineStorage);
        Assert.IsType<OpenTelemetryLoggerProvider>(Assert.Single(factory.Services.GetServices<ILoggerProvider>()));
    }

    [Fact]
    public async Task Startup_EnvironmentSourceSamplingConfigured_PassesBothValuesToAzureMonitor()
    {
        // Arrange
        await using var factory = EnvironmentFactory(
            FakeSecretClient.Returning("unused"),
            FakeConnectionString(),
            new()
            {
                [AzureMonitorExtensions.SamplingRatioSetting] = "0.5",
                [AzureMonitorExtensions.TracesPerSecondSetting] = "3"
            });

        // Act
        using var client = factory.CreateClient();
        var options = factory.Services.GetRequiredService<IOptionsMonitor<AzureMonitorOptions>>().CurrentValue;

        // Assert
        Assert.Equal(0.5F, options.SamplingRatio);
        Assert.Equal(3.0, options.TracesPerSecond);
    }

    [Fact]
    public async Task Startup_EnvironmentSourceWithoutVariable_FailsNamingTheVariable()
    {
        // Arrange
        await using var factory = EnvironmentFactory(FakeSecretClient.Returning("unused"), connectionString: null);

        // Act
        var failure = Record.Exception(() => factory.CreateClient());

        // Assert
        Assert.NotNull(failure);
        Assert.Contains(Chain(failure), e => e is InvalidOperationException
            && e.Message.Contains(AzureMonitorExtensions.EnvironmentConnectionStringSetting));
    }

    [Theory]
    [InlineData("not-a-connection-string")]
    [InlineData("segment-without-equals")]
    [InlineData("blank")]
    public async Task Startup_EnvironmentSourceMalformedValue_FailsWithoutRepeatingTheValue(string problem)
    {
        // Arrange
        const string wrongValue = "wrong-variable-value-5678";
        var value = problem switch
        {
            "not-a-connection-string" => wrongValue,
            // The distro's own parser would quote this segment; our check must run first.
            "segment-without-equals" => $"InstrumentationKey={Guid.Empty};{wrongValue}",
            _ => "   "
        };
        await using var factory = EnvironmentFactory(FakeSecretClient.Returning("unused"), value);

        // Act
        var failure = Record.Exception(() => factory.CreateClient());

        // Assert
        Assert.NotNull(failure);
        Assert.Contains(Chain(failure), e => e is InvalidOperationException
            && e.Message.Contains(AzureMonitorExtensions.EnvironmentConnectionStringSetting));
        Assert.DoesNotContain(wrongValue, failure.ToString());
    }

    [Fact]
    public async Task Startup_UnknownConnectionStringSource_FailsNamingTheSetting()
    {
        // Arrange
        await using var factory = EnabledFactory(
            FakeSecretClient.Returning(FakeConnectionString()),
            new() { [AzureMonitorExtensions.ConnectionStringSourceSetting] = "Plain" });

        // Act
        var failure = Record.Exception(() => factory.CreateClient());

        // Assert
        Assert.NotNull(failure);
        Assert.Contains(Chain(failure), e => e is InvalidOperationException
            && e.Message.Contains(AzureMonitorExtensions.ConnectionStringSourceSetting));
    }

    // ---- Helpers ----

    internal static QuotesApiFactory EnabledFactory(
        FakeSecretClient secrets,
        Dictionary<string, string?>? overrides = null,
        bool collectSpans = false,
        string otlpEndpoint = "")
    {
        var settings = new Dictionary<string, string?>
        {
            [AzureMonitorExtensions.EnabledSetting] = "true",
            [AzureMonitorExtensions.KeyVaultUriSetting] = VaultUri,
            [AzureMonitorExtensions.SecretNameSetting] = SecretName
        };
        foreach (var (key, value) in overrides ?? [])
            settings[key] = value;

        return new QuotesApiFactory
        {
            SecretClient = secrets,
            ApplicationInsightsSettings = settings,
            CollectSpans = collectSpans,
            OtlpEndpoint = otlpEndpoint
        };
    }

    internal static QuotesApiFactory EnvironmentFactory(
        FakeSecretClient secrets,
        string? connectionString,
        Dictionary<string, string?>? overrides = null)
    {
        var settings = new Dictionary<string, string?>
        {
            [AzureMonitorExtensions.EnabledSetting] = "true",
            [AzureMonitorExtensions.ConnectionStringSourceSetting] = AzureMonitorExtensions.EnvironmentSource,
            [AzureMonitorExtensions.EnvironmentConnectionStringSetting] = connectionString
        };
        foreach (var (key, value) in overrides ?? [])
            settings[key] = value;

        // The factory insists on a SecretClient whenever Azure Monitor is enabled, so that no
        // test can reach a real vault. Here it is only a tripwire: it must never be used.
        return new QuotesApiFactory { SecretClient = secrets, ApplicationInsightsSettings = settings };
    }

    // Shaped like a real connection string, but its ingestion endpoint is a loopback port
    // that was just closed, so anything the exporter sends is refused on this machine.
    internal static string FakeConnectionString()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return $"InstrumentationKey={Guid.Empty};IngestionEndpoint=http://127.0.0.1:{port}/";
    }

    private static async Task<HttpResponseMessage> PostQuoteAsync(HttpClient client, ActivityTraceId traceId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new CreateQuoteRequest("Ada", "Every trace counts."))
        };
        request.Headers.Add("traceparent", $"00-{traceId.ToHexString()}-{ActivitySpanId.CreateRandom().ToHexString()}-01");
        return await client.SendAsync(request, Ct);
    }

    private static IEnumerable<Exception> Chain(Exception failure)
    {
        var pending = new Stack<Exception>([failure]);
        while (pending.TryPop(out var current))
        {
            yield return current;
            if (current is AggregateException aggregate)
                foreach (var inner in aggregate.InnerExceptions) pending.Push(inner);
            else if (current.InnerException is not null)
                pending.Push(current.InnerException);
        }
    }
}
