using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;

namespace QuotesApi.Extensions;

// Day 11 piece 1: a deliberately slow endpoint, kept as a baseline for profiling.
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

        // INTENTIONALLY SLOW. Do not "fix" this here: the baseline must stay as it is
        // until the optimisation piece. Two known problems:
        //   1. N+1: one query for the author list, then one more query per author.
        //   2. Quotes.Author has no index, so every one of those queries scans the table.
        // "Authors" are the distinct values of Quotes.Author (there is no Authors table).
        app.MapGet("/api/quotes/slow-report", async (QuoteDbContext db, CancellationToken ct) =>
        {
            var authors = await db.Quotes
                .AsNoTracking()
                .Select(q => q.Author)
                .Distinct()
                .OrderBy(author => author)
                .ToListAsync(ct);

            var rows = new List<SlowReportRow>(authors.Count);
            foreach (var author in authors)
            {
                // One round trip per author, loading every full row (including Text).
                var quotes = await db.Quotes
                    .AsNoTracking()
                    .Where(q => q.Author == author)
                    .ToListAsync(ct);

                rows.Add(new SlowReportRow(
                    author,
                    quotes.Count,
                    quotes.Sum(q => (long)q.Text.Length),
                    quotes.Max(q => q.Id)));
            }

            return Results.Ok(new SlowReport(rows.Count, rows.Sum(r => r.QuoteCount), rows));
        });

        return app;
    }

    public sealed record SlowReportRow(string Author, int QuoteCount, long TotalTextLength, int LatestQuoteId);

    public sealed record SlowReport(int AuthorCount, int QuoteCount, IReadOnlyList<SlowReportRow> Authors);
}
