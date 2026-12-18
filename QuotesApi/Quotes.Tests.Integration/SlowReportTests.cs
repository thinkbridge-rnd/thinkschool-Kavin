using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.Integration;

// Day 11 piece 1: the deliberately slow report. Checks that it is off by default, that
// its result is correct, and that it really has the N+1 shape (1 + one query per author).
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
    }

    [Fact]
    public async Task SlowReport_Enabled_RunsOneQueryForAuthorsPlusOnePerAuthor()
    {
        await using var factory = EnabledFactory(captureLogs: true);
        await SeedAsync(factory);
        using var client = factory.CreateClient();
        var before = ExecutedCommands(factory);

        using var response = await client.GetAsync(Route, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        ExecutedCommands(factory).Should().Be(before + 1 + 3); // 1 authors query + 3 authors
    }

    private static int ExecutedCommands(QuotesApiFactory factory) => factory.Logs.Entries.Count(e =>
        e.Category == "Microsoft.EntityFrameworkCore.Database.Command" && e.Text.Contains("Executed DbCommand"));
}
