using MediatR;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Authorization;
using QuotesApi.Data;
using QuotesApi.Models;

namespace QuotesApi.Features.Quotes;

// Read model for a "quote summary" list screen. Shaped for the screen, not for the
// domain: one row per quote with derived values already computed by the database.
public sealed record QuoteSummaryDto(
    int Id,
    string Author,
    string Preview,          // first PreviewLength Unicode code points of the text
    bool IsPreviewTruncated, // true when Preview is shorter than the text
    int CharacterCount,      // Unicode code points, trailing spaces included
    int CollectionCount,     // how many collections contain this quote
    string OwnerType);       // "internal", "entra" or "unknown" (no recorded owner)

public sealed record GetQuoteSummariesQuery(int Page, int Size)
    : IRequest<IReadOnlyList<QuoteSummaryDto>>;

// Read side: no domain entities, no repository, no tracking. Only a SELECT runs.
// Soft-deleted quotes are hidden by the global query filter on Quote.
//
// A "character" here is a Unicode code point, on every provider: an emoji or other supplementary
// character counts once and is never cut in half by the preview. Grapheme clusters are not
// handled (a Tamil consonant and its vowel sign are two code points). SQLite already counts code
// points; SQL Server counts UTF-16 units unless the _SC collation is applied, so it is applied
// below. Counting happens in the database, so only the 80-character preview is transferred.
public sealed class GetQuoteSummariesQueryHandler(QuoteDbContext db)
    : IRequestHandler<GetQuoteSummariesQuery, IReadOnlyList<QuoteSummaryDto>>
{
    public const int PreviewLength = 80;

    // Supplementary-character-aware collation (SQL Server 2012+). Only the comparison rules of
    // the expression change; the column and its data are not touched.
    private const string SupplementaryCollation = "Latin1_General_100_CI_AS_SC";

    public async Task<IReadOnlyList<QuoteSummaryDto>> Handle(GetQuoteSummariesQuery query, CancellationToken ct)
    {
        // Direct callers (not only the HTTP endpoint) get the same protection, including the
        // int overflow of (page - 1) * size.
        if (!PaginationRules.IsValid(query.Page, query.Size))
            throw new ArgumentOutOfRangeException(nameof(query),
                $"Page must be at least 1 and size between 1 and {PaginationRules.MaxSize}.");

        return await Project(db, query.Page, query.Size).ToListAsync(ct);
    }

    // Public so tests can print the generated SQL with ToQueryString().
    public static IQueryable<QuoteSummaryDto> Project(QuoteDbContext db, int page, int size)
    {
        var pageOfQuotes = db.Quotes
            .AsNoTracking()
            .OrderBy(q => q.Id) // deterministic: Id is unique, so paging never skips or repeats a row
            .Skip((page - 1) * size)
            .Take(size);

        // Step 1 is the only provider-specific part: which collation the text is read under.
        var rows = db.Database.IsSqlServer()
            ? pageOfQuotes.Select(q => new
            {
                q.Id, q.Author, q.OwnerId, Text = EF.Functions.Collate(q.Text, SupplementaryCollation)
            })
            : pageOfQuotes.Select(q => new { q.Id, q.Author, q.OwnerId, q.Text });

        return rows            .Select(r => new QuoteSummaryDto(
                r.Id,
                r.Author,
                r.Text.Substring(0, PreviewLength),
                // Appending "." keeps trailing spaces: SQL Server LEN ignores them otherwise.
                (r.Text + ".").Length - 1 > PreviewLength,
                (r.Text + ".").Length - 1,
                // One correlated subquery in the same SELECT, not one query per quote.
                db.Collections.Count(c => c.Items.Any(i => i.QuoteId == r.Id)),
                r.OwnerId == null ? "unknown"
                    : r.OwnerId.StartsWith(OwnerResolver.InternalPrefix) ? "internal"
                    : r.OwnerId.StartsWith(OwnerResolver.EntraPrefix) ? "entra"
                    : "unknown"));
    }
}