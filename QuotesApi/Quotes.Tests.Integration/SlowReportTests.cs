using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.Integration;

// Day 11 pieces 1 and 2: the profiling report. Checks that it is off by default, that its
// result is correct (soft-deleted quotes, empty data, repeated authors) and that the
// optimised version needs exactly one database command (piece 1 needed 1 + one per author).
public sealed class SlowReportTests
{
    private const string Route = "/api/quotes/slow-report";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static QuotesApiFactory EnabledFactory(bool captureLogs = false) => new()
    {
        CaptureAllLogs = captureLogs,
        SettingOverrides = new Dictionary<string, string?> { [ProfilingEndpointExtensions.EnableSlowReportSetting] = "true" }
    };

    private static async Task SeedAsync(QuotesApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        foreach (var (author, text, deleted) in new[]
        {
            ("Ada", "abc", false), ("Ada", "abcde", false), ("Ada", "deleted", true),
            ("Bob", "xy", false), ("Cy", "hello", false), ("Cy", "o", false)
        })
        {
            var quote = Quote.Create(author, text, "internal:1").Value;
            if (deleted) quote.Delete();
            db.Quotes.Add(quote);
        }
        await db.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task SlowReport_NotEnabled_Returns404()
    {
        await using var factory = new QuotesApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Route, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SlowReport_EnabledInProduction_Throws()
    {
        // The test factory pins the environment to "Testing", so the guard is called on a
        // Production host directly.
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(
            new Microsoft.AspNetCore.Builder.WebApplicationOptions { EnvironmentName = "Production" });
        builder.Configuration[ProfilingEndpointExtensions.EnableSlowReportSetting] = "true";
        await using var app = builder.Build();

        var act = () => app.MapProfilingEndpoints();

        act.Should().Throw<InvalidOperationException>().WithMessage("*Production*");
    }

    [Fact]
    public async Task SlowReport_Enabled_ReturnsCorrectPerAuthorTotalsAndIgnoresDeletedQuotes()
    {
        await using var factory = EnabledFactory();
        await SeedAsync(factory);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Route, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var report = await response.Content.ReadFromJsonAsync<ProfilingEndpointExtensions.SlowReport>(Ct);
        report!.AuthorCount.Should().Be(3);
        report.QuoteCount.Should().Be(5); // the soft-deleted "Ada" quote is not counted
        report.Authors.Select(a => (a.Author, a.QuoteCount, a.TotalTextLength)).Should().Equal(
            ("Ada", 2, 8L), ("Bob", 1, 2L), ("Cy", 2, 6L));
        report.Authors.Select(a => a.LatestQuoteId).Should().Equal(2, 4, 6); // highest live Id per author
    }

    [Fact]
    public async Task SlowReport_Enabled_NoQuotes_ReturnsEmptyReport()
    {
        await using var factory = EnabledFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Route, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var report = await response.Content.ReadFromJsonAsync<ProfilingEndpointExtensions.SlowReport>(Ct);
        report!.AuthorCount.Should().Be(0);
        report.QuoteCount.Should().Be(0);
        report.Authors.Should().BeEmpty();
    }

    [Fact]
    public async Task SlowReport_Enabled_AuthorWithOnlyDeletedQuotes_IsNotListed()
    {
        await using var factory = EnabledFactory();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
            var gone = Quote.Create("Gone", "only deleted", "internal:1").Value;
            gone.Delete();
            db.Quotes.Add(gone);
            db.Quotes.Add(Quote.Create("Kept", "live", "internal:1").Value);
            await db.SaveChangesAsync(Ct);
        }
        using var client = factory.CreateClient();

        var report = await client.GetFromJsonAsync<ProfilingEndpointExtensions.SlowReport>(Route, Ct);

        report!.Authors.Select(a => a.Author).Should().Equal("Kept");
        report.AuthorCount.Should().Be(1);
        report.QuoteCount.Should().Be(1);
    }

    [Fact]
    public async Task SlowReport_Enabled_RunsExactlyOneDatabaseCommand()
    {
        await using var factory = EnabledFactory(captureLogs: true);
        await SeedAsync(factory);
        using var client = factory.CreateClient();
        var before = ExecutedCommands(factory);

        using var response = await client.GetAsync(Route, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        ExecutedCommands(factory).Should().Be(before + 1); // not 1 + one per author (3 authors here)
    }

    private static int ExecutedCommands(QuotesApiFactory factory) => factory.Logs.Entries.Count(e =>
        e.Category == "Microsoft.EntityFrameworkCore.Database.Command" && e.Text.Contains("Executed DbCommand"));
}
