using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuotesApi.Extensions;
using QuotesApi.Models;
using QuotesApi.Repositories;
using Serilog.Events;
using Xunit;

namespace Quotes.Tests.Integration;

// OpenTelemetry tracing: the spans the API produces through its real registration, how
// they nest, that they share the Serilog TraceId, and what they must not contain. Each
// request sends its own W3C traceparent, and every assertion selects spans by that trace
// id, because ActivitySource listeners are process-wide (other test hosts' spans arrive too).
public sealed class TracingTests
{
    private const string AspNetCoreSource = "Microsoft.AspNetCore";
    private const string EfCoreSource = "OpenTelemetry.Instrumentation.EntityFrameworkCore";
    private const string HttpClientSource = "System.Net.Http";
    private const string AddItemRoute = "/api/collections/{id:int}/items";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AddCollectionItem_WithTraceparent_NestsCustomSpanAndEfCoreSpansUnderTheRequestSpan()
    {
        // Arrange
        await using var factory = new QuotesApiFactory { CollectSpans = true };
        using var client = await factory.CreateAuthenticatedClientAsync(Ct);
        var quote = await CreateQuoteAsync(client);
        var collection = await CreateCollectionAsync(client);
        var traceId = ActivityTraceId.CreateRandom();
        var callerSpanId = ActivitySpanId.CreateRandom();

        // Act
        using var response = await AddItemAsync(client, collection.Id, quote.Id, traceId, callerSpanId);
        var spans = await factory.Spans.WaitForServerSpanAsync(traceId, Ct);

        // Assert: HTTP server span, continuing the caller's trace
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var server = Assert.Single(spans, s => s.Kind == ActivityKind.Server);
        Assert.Equal(AspNetCoreSource, server.Source.Name);
        Assert.Equal(callerSpanId, server.ParentSpanId);
        Assert.Equal("POST " + AddItemRoute, server.DisplayName);
        Assert.Equal(AddItemRoute, server.GetTagItem("http.route"));
        Assert.Equal(200, server.GetTagItem("http.response.status_code"));

        // Custom business span, child of the request span
        var custom = Assert.Single(spans, s => s.Source.Name == TelemetryExtensions.ServiceName);
        Assert.Equal(AddCollectionItemEndpoint.ActivityName, custom.OperationName);
        Assert.Equal(ActivityKind.Internal, custom.Kind);
        Assert.Equal(server.SpanId, custom.ParentSpanId);
        Assert.Equal(collection.Id, custom.GetTagItem(AddCollectionItemEndpoint.CollectionIdTag));
        Assert.Equal(quote.Id, custom.GetTagItem(AddCollectionItemEndpoint.QuoteIdTag));
        Assert.Equal("added", custom.GetTagItem(AddCollectionItemEndpoint.OutcomeTag));

        // EF Core spans (this instrumentation still uses the older db.* attribute names):
        // all inside the custom span, covering the two reads and the write.
        var database = spans.Where(s => s.Source.Name == EfCoreSource).ToList();
        Assert.All(database, s =>
        {
            Assert.True(IsWithin(s, custom, spans), $"EF Core span {s.SpanId} is outside the custom span.");
            Assert.Equal(ActivityKind.Client, s.Kind);
            Assert.Equal("sqlite", s.GetTagItem("db.system"));
        });
        Assert.Contains(database, s => s.ParentSpanId == custom.SpanId);
        var statements = database.Select(Statement).ToList();
        Assert.Contains(statements, sql => sql.Contains("FROM \"Collections\""));
        Assert.Contains(statements, sql => sql.Contains("FROM \"Quotes\""));
        Assert.Contains(statements, sql => sql.Contains("INSERT INTO \"CollectionItems\""));
    }

    [Fact]
    public async Task AddCollectionItem_SerilogEvents_ShareTheSpanTraceIdAndTheAppEventNamesTheCustomSpan()
    {
        // Arrange
        await using var factory = new QuotesApiFactory { CollectSpans = true };
        using var client = await factory.CreateAuthenticatedClientAsync(Ct);
        var quote = await CreateQuoteAsync(client);
        var collection = await CreateCollectionAsync(client);
        var traceId = ActivityTraceId.CreateRandom();

        // Act
        using var response = await AddItemAsync(client, collection.Id, quote.Id, traceId);
        await response.Content.ReadAsStringAsync(Ct);
        var spans = await factory.Spans.WaitForServerSpanAsync(traceId, Ct);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var custom = Assert.Single(spans, s => s.OperationName == AddCollectionItemEndpoint.ActivityName);
        var events = factory.Logs.Events.Where(e => e.TraceId == traceId).ToList();
        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.Equal(traceId.ToHexString(), CapturingLogSink.ValueOf(e, LoggingExtensions.TraceIdProperty)));

        // The repository writes this event inside the custom span, so Serilog records
        // that span's id (@sp): a log line can be found from the trace and vice versa.
        var updated = Assert.Single(events, e => e.MessageTemplate.Text == "Updated collection {CollectionId}");
        Assert.Equal(custom.SpanId, updated.SpanId);
    }

    public static TheoryData<string> RejectedOutcomes => ["collection_not_found", "forbidden", "quote_not_found"];

    [Theory]
    [MemberData(nameof(RejectedOutcomes))]
    public async Task AddCollectionItem_Rejected_CustomSpanRecordsTheOutcomeAndNoWriteRuns(string outcome)
    {
        // Arrange
        await using var factory = new QuotesApiFactory { CollectSpans = true };
        using var client = await factory.CreateAuthenticatedClientAsync(Ct);
        var quote = await CreateQuoteAsync(client);
        var ownCollection = await CreateCollectionAsync(client);
        var (collectionId, quoteId, expectedStatus) = outcome switch
        {
            "collection_not_found" => (ownCollection.Id + 1000, quote.Id, HttpStatusCode.NotFound),
            "forbidden" => (await CreateForeignCollectionAsync(factory), quote.Id, HttpStatusCode.Forbidden),
            _ => (ownCollection.Id, quote.Id + 1000, HttpStatusCode.NotFound)
        };
        var traceId = ActivityTraceId.CreateRandom();

        // Act
        using var response = await AddItemAsync(client, collectionId, quoteId, traceId);
        var spans = await factory.Spans.WaitForServerSpanAsync(traceId, Ct);

        // Assert
        Assert.Equal(expectedStatus, response.StatusCode);
        var custom = Assert.Single(spans, s => s.OperationName == AddCollectionItemEndpoint.ActivityName);
        Assert.Equal(outcome, custom.GetTagItem(AddCollectionItemEndpoint.OutcomeTag));
        Assert.Equal(ActivityStatusCode.Unset, custom.Status);
        Assert.DoesNotContain(spans.Where(s => s.Source.Name == EfCoreSource).Select(Statement),
            sql => sql.Contains("INSERT") || sql.Contains("UPDATE") || sql.Contains("DELETE"));
    }

    [Fact]
    public async Task ConcurrentAddItemRequests_EachTraceHoldsOnlyItsOwnSpansAndLogEvents()
    {
        // Arrange
        const int requestCount = 10;
        await using var factory = new QuotesApiFactory { CollectSpans = true };
        using var client = await factory.CreateAuthenticatedClientAsync(Ct);
        var quote = await CreateQuoteAsync(client);
        var collections = new List<CollectionResponse>();
        for (var i = 0; i < requestCount; i++)
            collections.Add(await CreateCollectionAsync(client));
        var traceIds = collections.Select(_ => ActivityTraceId.CreateRandom()).ToArray();

        // Act
        var responses = await Task.WhenAll(collections.Select((c, i) => AddItemAsync(client, c.Id, quote.Id, traceIds[i])));
        var traces = await Task.WhenAll(traceIds.Select(id => factory.Spans.WaitForServerSpanAsync(id, Ct)));

        // Assert
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        for (var i = 0; i < requestCount; i++)
        {
            var spans = traces[i];
            var server = Assert.Single(spans, s => s.Kind == ActivityKind.Server);
            var custom = Assert.Single(spans, s => s.OperationName == AddCollectionItemEndpoint.ActivityName);
            Assert.Equal(server.SpanId, custom.ParentSpanId);
            Assert.Equal(collections[i].Id, custom.GetTagItem(AddCollectionItemEndpoint.CollectionIdTag));
            Assert.All(spans.Where(s => s.Source.Name == EfCoreSource), s => Assert.True(IsWithin(s, custom, spans)));

            var updated = Assert.Single(factory.Logs.Events,
                e => e.TraceId == traceIds[i] && e.MessageTemplate.Text == "Updated collection {CollectionId}");
            Assert.Equal(collections[i].Id, ((ScalarValue)updated.Properties["CollectionId"]).Value);
            Assert.Equal(custom.SpanId, updated.SpanId);
        }

        foreach (var r in responses)
            r.Dispose();
    }

    [Fact]
    public async Task LoginRefreshAndAddItem_EmittedSpanAttributes_ContainNoCredentialsTokensOrParameterValues()
    {
        // Arrange
        await using var factory = new QuotesApiFactory { CollectSpans = true };
        await factory.EnsureTestUserAsync(Ct);
        using var client = factory.CreateClient();
        var loginTrace = ActivityTraceId.CreateRandom();
        var refreshTrace = ActivityTraceId.CreateRandom();
        var addTrace = ActivityTraceId.CreateRandom();

        // Act: the password, both refresh tokens and the access token all cross the API.
        using var loginResponse = await SendAsync(client, HttpMethod.Post, "/api/auth/login", loginTrace,
            new LoginRequest(QuotesApiFactory.TestUserEmail, factory.TestUserPassword));
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        var login = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>(Ct))!;

        using var refreshResponse = await SendAsync(client, HttpMethod.Post, "/api/auth/refresh", refreshTrace,
            new RefreshTokenRequest(login.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, refreshResponse.StatusCode);
        var refreshed = (await refreshResponse.Content.ReadFromJsonAsync<LoginResponse>(Ct))!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", refreshed.AccessToken);
        var quote = await CreateQuoteAsync(client);
        var collection = await CreateCollectionAsync(client);
        using var addResponse = await AddItemAsync(client, collection.Id, quote.Id, addTrace);
        Assert.Equal(HttpStatusCode.OK, addResponse.StatusCode);

        var spans = new List<Activity>();
        foreach (var traceId in new[] { loginTrace, refreshTrace, addTrace })
            spans.AddRange(await factory.Spans.WaitForServerSpanAsync(traceId, Ct));

        // Assert: checked against every attribute actually emitted, not instrumentation defaults
        string[] secrets =
        [
            factory.TestUserPassword, login.AccessToken, login.RefreshToken, refreshed.AccessToken,
            refreshed.RefreshToken, Convert.ToBase64String(factory.SigningKey), factory.DatabaseConnectionString,
            QuotesApiFactory.TestUserEmail
        ];
        var attributes = spans.SelectMany(s => s.TagObjects
            .Select(tag => (tag.Key, Value: Convert.ToString(tag.Value) ?? string.Empty))
            .Append((Key: "DisplayName", Value: s.DisplayName))).ToList();

        Assert.Contains(spans, s => s.Source.Name == EfCoreSource);
        Assert.All(attributes, attribute =>
        {
            Assert.DoesNotContain(secrets, secret => attribute.Value.Contains(secret, StringComparison.Ordinal));
            Assert.False(attribute.Key.StartsWith("db.query.parameter", StringComparison.Ordinal), attribute.Key);
            Assert.False(attribute.Key.StartsWith("http.request.header", StringComparison.Ordinal), attribute.Key);
            Assert.False(attribute.Key.StartsWith("http.response.header", StringComparison.Ordinal), attribute.Key);
        });
    }

    [Fact]
    public async Task OutboundHttpClientCall_IsTracedAsAChildSpan_WithItsQueryValuesRedacted()
    {
        // Arrange: the API's TracerProvider, and a real loopback endpoint (a stub handler
        // would bypass the socket handler that creates the client span).
        await using var factory = new QuotesApiFactory { CollectSpans = true };
        _ = factory.Services;
        await using var endpoint = await StartLoopbackEndpointAsync();
        const string secret = "query-secret-value";
        using var http = new HttpClient();

        // Act
        ActivityTraceId traceId;
        ActivitySpanId parentSpanId;
        using (var parent = TelemetryExtensions.ActivitySource.StartActivity("test.outbound_call"))
        {
            Assert.NotNull(parent);
            (traceId, parentSpanId) = (parent.TraceId, parent.SpanId);
            using var response = await http.GetAsync($"{endpoint.Urls.First()}/ping?token={secret}", Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var spans = await factory.Spans.WaitForAsync(traceId,
            s => s.Any(span => span.Source.Name == HttpClientSource) && s.Any(span => span.Kind == ActivityKind.Server), Ct);

        // Assert
        var outbound = Assert.Single(spans, s => s.Source.Name == HttpClientSource);
        Assert.Equal(ActivityKind.Client, outbound.Kind);
        Assert.Equal(parentSpanId, outbound.ParentSpanId);
        Assert.Equal(200, outbound.GetTagItem("http.response.status_code"));
        // .NET 10's HttpClient replaces the whole query with "*" before the span sees it.
        Assert.Equal($"{endpoint.Urls.First()}/ping?*", outbound.GetTagItem("url.full"));
        Assert.DoesNotContain(outbound.TagObjects, tag => Convert.ToString(tag.Value)!.Contains(secret));

        // The traceparent was propagated: the receiving server continued the same trace.
        var received = Assert.Single(spans, s => s.Kind == ActivityKind.Server);
        Assert.Equal(outbound.SpanId, received.ParentSpanId);
    }

    [Fact]
    public async Task DevelopmentEnvironment_TestHost_HasNoOtlpEndpointAlthoughAppsettingsSetsOne()
    {
        // Arrange
        await using var factory = new QuotesApiFactory();
        await using var development = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Development"));

        // Act
        var configuration = (IConfigurationRoot)development.Services.GetRequiredService<IConfiguration>();
        var fromDevelopmentFile = configuration.Providers
            .OfType<JsonConfigurationProvider>()
            .Single(p => p.Source.Path == "appsettings.Development.json");

        // Assert: the file sets an endpoint, and the factory's setting overrides it.
        Assert.True(fromDevelopmentFile.TryGet(TelemetryExtensions.OtlpEndpointSetting, out var configured));
        Assert.Equal("http://localhost:4317", configured);
        Assert.True(string.IsNullOrEmpty(configuration[TelemetryExtensions.OtlpEndpointSetting]));
    }

    [Fact]
    public async Task BrokenCollector_RequestsStillSucceed_AndTheExporterDidTryToExport()
    {
        // Arrange: a collector that accepts each connection and drops it at once.
        using var collector = new BrokenCollector();
        var factory = new QuotesApiFactory { OtlpEndpoint = $"http://127.0.0.1:{collector.Port}" };
        HttpStatusCode status;

        // Act
        try
        {
            using var client = await factory.CreateAuthenticatedClientAsync(Ct);
            using var response = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Spans may be lost."), Ct);
            status = response.StatusCode;
        }
        finally
        {
            // Stopping the host flushes the batch exporter, which then tries the collector.
            await factory.DisposeAsync();
        }

        // Assert: the request was unaffected, and the export really was attempted. Bounded
        // wait: the connection can be queued in the listen backlog before it is accepted.
        Assert.Equal(HttpStatusCode.Created, status);
        await collector.FirstConnection.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("ftp://collector.example.test:4317")]
    [InlineData("http://user:otlp-password@collector.example.test:4317")]
    public async Task InvalidOtlpEndpoint_StartupFails_WithoutRepeatingTheValue(string endpoint)
    {
        // Arrange
        await using var factory = new QuotesApiFactory { OtlpEndpoint = endpoint };

        // Act
        var failure = Record.Exception(() => factory.CreateClient());

        // Assert
        var invalid = Assert.IsType<InvalidOperationException>(Unwrap(failure));
        Assert.Contains(TelemetryExtensions.OtlpEndpointSetting, invalid.Message);
        Assert.DoesNotContain(endpoint, invalid.Message);
        Assert.DoesNotContain("otlp-password", invalid.Message);
    }

    // ---- Helpers ----

    // The EF Core instrumentation subscribes to EF Core's process-wide DiagnosticListener,
    // so each test host alive in this process adds its own span for every command, nested
    // in the one before. An API process has one host, so one span per command (the Jaeger
    // trace shows this); here a span only has to be somewhere under the ancestor.
    private static bool IsWithin(Activity span, Activity ancestor, IReadOnlyList<Activity> trace)
    {
        var byId = trace.ToDictionary(s => s.SpanId);
        for (var parent = span.ParentSpanId; byId.TryGetValue(parent, out var next); parent = next.ParentSpanId)
        {
            if (parent == ancestor.SpanId)
                return true;
        }
        return false;
    }

    private static string Statement(Activity span) => span.GetTagItem("db.statement") as string ?? string.Empty;

    private static Exception? Unwrap(Exception? failure)
    {
        while (failure is AggregateException or TargetInvocationException && failure.InnerException is not null)
            failure = failure.InnerException;
        return failure;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, ActivityTraceId traceId, object body,
        ActivitySpanId? parentSpanId = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        var parent = (parentSpanId ?? ActivitySpanId.CreateRandom()).ToHexString();
        request.Headers.Add("traceparent", $"00-{traceId.ToHexString()}-{parent}-01");
        return await client.SendAsync(request, Ct);
    }

    private static Task<HttpResponseMessage> AddItemAsync(
        HttpClient client, int collectionId, int quoteId, ActivityTraceId traceId, ActivitySpanId? parentSpanId = null) =>
        SendAsync(client, HttpMethod.Post, $"/api/collections/{collectionId}/items", traceId,
            new AddCollectionItemRequest(quoteId), parentSpanId);

    private static async Task<QuoteResponse> CreateQuoteAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Traces tell the story."), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct))!;
    }

    private static async Task<CollectionResponse> CreateCollectionAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/collections", new CreateCollectionRequest("Reading list"), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CollectionResponse>(Ct))!;
    }

    // Owned by someone else, so the test user's add is forbidden.
    private static async Task<int> CreateForeignCollectionAsync(QuotesApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var collections = scope.ServiceProvider.GetRequiredService<ICollectionRepository>();
        var collection = new Collection("Someone else's list", "internal:999999");
        await collections.AddAsync(collection, Ct);
        return collection.Id;
    }

    private static async Task<WebApplication> StartLoopbackEndpointAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.MapGet("/ping", () => Results.Text("pong"));
        await app.StartAsync(Ct);
        return app;
    }

    // Stands in for a collector that is down or broken: it accepts TCP connections (so the
    // test can see that the exporter tried) and closes each one without answering.
    private sealed class BrokenCollector : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource _firstConnection = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public BrokenCollector()
        {
            _listener.Start();
            _ = AcceptAndDropAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public Task FirstConnection => _firstConnection.Task;

        private async Task AcceptAndDropAsync()
        {
            try
            {
                while (true)
                {
                    using var connection = await _listener.AcceptTcpClientAsync();
                    _firstConnection.TrySetResult();
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException)
            {
                // Dispose stopped the listener.
            }
        }

        public void Dispose() => _listener.Stop();
    }
}
