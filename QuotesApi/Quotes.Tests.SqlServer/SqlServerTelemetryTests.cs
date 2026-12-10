using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Quotes.Tests.Integration;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.SqlServer;

// EF Core and SqlClient instrumentation listen to process-wide DiagnosticListeners, so every
// host alive in this process would add its own spans to each command. These tests run alone,
// like the API in production: one host, so each span here comes from this host.
[CollectionDefinition(nameof(SqlServerTelemetryTests), DisableParallelization = true)]
public sealed class SqlServerTelemetryCollection;

// Database spans on SQL Server: exactly one per command, with or without Azure Monitor
// (whose distro adds SqlClient instrumentation that cannot be switched off).
[Collection(nameof(SqlServerTelemetryTests))]
public sealed class SqlServerTelemetryTests(SqlServerContainerFixture sqlServer)
{
    private const string EfCoreSource = "OpenTelemetry.Instrumentation.EntityFrameworkCore";
    private const string AzureMonitorSqlClientSource = "Azure.Monitor.OpenTelemetry.AspNetCore";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreateQuote_AzureMonitorOff_OneEfCoreSpanPerCommandWithItsStatement()
    {
        // Arrange
        await using var factory = new SqlServerApiFactory(sqlServer) { CollectSpans = true };

        // Act
        var database = await DatabaseSpansOfCreateQuoteAsync(factory);

        // Assert
        Assert.NotEmpty(database);
        Assert.All(database, span =>
        {
            Assert.Equal(EfCoreSource, span.Source.Name);
            Assert.False(string.IsNullOrEmpty(span.GetTagItem("db.statement") as string));
        });
        AssertNoneNested(database);
    }

    [Fact]
    public async Task CreateQuote_AzureMonitorOn_OneSqlClientSpanPerCommandAndNoEfCoreDuplicate()
    {
        // Arrange
        await using var factory = new SqlServerApiFactory(sqlServer)
        {
            CollectSpans = true,
            AzureMonitorSecrets = FakeSecretClient.Returning(
                $"InstrumentationKey={Guid.Empty};IngestionEndpoint=http://127.0.0.1:9/")
        };

        // Act
        var database = await DatabaseSpansOfCreateQuoteAsync(factory);

        // Assert: the EF Core instrumentation skipped SQL Server, so the distro's SqlClient
        // span is the only one for each command.
        Assert.NotEmpty(database);
        Assert.All(database, span => Assert.Equal(AzureMonitorSqlClientSource, span.Source.Name));
        AssertNoneNested(database);
    }

    private static async Task<IReadOnlyList<Activity>> DatabaseSpansOfCreateQuoteAsync(SqlServerApiFactory factory)
    {
        using var client = await factory.CreateAuthenticatedClientAsync("trace@example.test", Ct);
        var traceId = ActivityTraceId.CreateRandom();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new CreateQuoteRequest("Ada", "One span per command."))
        };
        request.Headers.Add("traceparent", $"00-{traceId.ToHexString()}-{ActivitySpanId.CreateRandom().ToHexString()}-01");

        using var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var spans = await factory.Spans.WaitForServerSpanAsync(traceId, Ct);
        return spans.Where(span => Equals(span.GetTagItem("db.system"), "mssql")).ToList();
    }

    // A database span inside another one would be the same command traced twice.
    private static void AssertNoneNested(IReadOnlyList<Activity> database)
    {
        var ids = database.Select(span => span.SpanId).ToHashSet();
        Assert.All(database, span => Assert.DoesNotContain(span.ParentSpanId, ids));
    }
}
