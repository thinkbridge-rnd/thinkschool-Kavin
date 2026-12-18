using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;

namespace QuotesApi.Extensions;

// Day 11 pieces 1 and 2: the profiling report endpoint (slow in piece 1, optimised in piece 2).
// It is only mapped when Profiling:EnableSlowReport is true (default: absent = off),
// and never in Production, so the slow code path cannot be reached by accident.
public static class ProfilingEndpointExtensions
{
    public const string EnableSlowReportSetting = "Profiling:EnableSlowReport";

    public static WebApplication MapProfilingEndpoints(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>(EnableSlowReportSetting))
            return app;

        if (app.Environment.IsProduction())
            throw new InvalidOperationException(
                $"{EnableSlowReportSetting} must not be enabled in the Production environment.");

        // Day 11 piece 2: the Piece 1 N+1 version (1 + 100 queries, a full scan each) is replaced
        // by one server-side GROUP BY. The response contract is unchanged. "Authors" are the
        // distinct values of Quotes.Author (there is no Authors table); the soft-delete query
        // filter still applies. The original implementation stays reproducible from commit
        // f68f29e (see Day11/piece2/scripts/run-baseline.ps1).
        app.MapGet("/api/quotes/slow-report", async (QuoteDbContext db, CancellationToken ct) =>
        {
            var rows = await db.Quotes
                .AsNoTracking()
                .GroupBy(q => q.Author)
                .OrderBy(g => g.Key)
                .Select(g => new SlowReportRow(
                    g.Key,
                    g.Count(),
                    // "+ x" then "- 1": SQL Server LEN() ignores trailing spaces, C# Length does
                    // not. This keeps the exact C# length the N+1 version summed in memory.
                    g.Sum(q => (long)(q.Text + "x").Length - 1),
                    g.Max(q => q.Id)))
                .ToListAsync(ct);

            return Results.Ok(new SlowReport(rows.Count, rows.Sum(r => r.QuoteCount), rows));
        });

        return app;
    }

    public sealed record SlowReportRow(string Author, int QuoteCount, long TotalTextLength, int LatestQuoteId);

    public sealed record SlowReport(int AuthorCount, int QuoteCount, IReadOnlyList<SlowReportRow> Authors);
}
