using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Services;

namespace QuotesApi.BackgroundJobs;

public interface IQuoteReportGenerator
{
    Task<QuoteReport> GenerateAsync(CancellationToken cancellationToken);
}

// Scoped, because it needs the scoped QuoteDbContext. The worker resolves it from a new
// scope for every job, never from the root provider.
public sealed class QuoteReportGenerator(QuoteDbContext db, IClock clock) : IQuoteReportGenerator
{
    public async Task<QuoteReport> GenerateAsync(CancellationToken cancellationToken)
    {
        // db.Quotes already applies the soft-delete filter, so deleted quotes are not counted.
        // Quotes are readable without a token (GET /api/quotes), so a report over all of them
        // exposes nothing that is not already public. One GROUP BY: one database command.
        var rows = await db.Quotes
            .AsNoTracking()
            .GroupBy(q => q.Author)
            .OrderBy(g => g.Key)
            .Select(g => new QuoteReportRow(
                g.Key,
                g.Count(),
                // "+ x" then "- 1": SQL Server LEN() ignores trailing spaces, C# Length does not.
                g.Sum(q => (long)(q.Text + "x").Length - 1)))
            .ToListAsync(cancellationToken);

        return new QuoteReport(clock.UtcNow, rows.Count, rows.Sum(r => r.QuoteCount), rows);
    }
}
