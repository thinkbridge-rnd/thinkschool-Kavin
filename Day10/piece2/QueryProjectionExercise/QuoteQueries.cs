using Microsoft.EntityFrameworkCore;
using QuotesApi.Models;

namespace QueryProjectionExercise;

// The fields a caller of the list view needs. Quote has 5 columns; this needs 3.
public sealed record QuoteSummary(int Id, string Author, string Text);

public sealed record FilterResult(IReadOnlyList<QuoteSummary> Quotes, int RowsFetchedFromDatabase);

// All queries share one filter (not deleted, author starts with the prefix), one ORDER BY (Id)
// and AsNoTracking, so they can only differ in what the exercise wants to compare.
public static class QuoteQueries
{
    // "Author 04" matches Author 040..049: 1,000 of the 10,000 seeded quotes.
    public const string AuthorPrefix = "Author 04";
    public const int MatchingQuoteCount = 1_000;

    // 1. Original: complete Quote entities (all 5 columns).
    public static IQueryable<Quote> WholeEntity(ExerciseDbContext context, string authorPrefix) =>
        context.Quotes
            .AsNoTracking()
            .Where(q => !q.IsDeleted && q.Author.StartsWith(authorPrefix))
            .OrderBy(q => q.Id);

    // 2. Equivalent DTO projection: same filter, order and tracking mode, but only the
    //    required columns reach SQL Server.
    public static IQueryable<QuoteSummary> Projected(ExerciseDbContext context, string authorPrefix) =>
        context.Quotes
            .AsNoTracking()
            .Where(q => !q.IsDeleted && q.Author.StartsWith(authorPrefix))
            .OrderBy(q => q.Id)
            .Select(q => new QuoteSummary(q.Id, q.Author, q.Text));

    // 3. Accidental client-side filtering: AsEnumerable() ends the SQL query. The SQL has no
    //    WHERE, every row is fetched, and the Where below runs in .NET. Ordinal comparison is
    //    the .NET equivalent of the data in this exercise (see README, limitations).
    public static FilterResult ClientSideFiltered(ExerciseDbContext context, string authorPrefix)
    {
        var fetched = 0;
        var quotes = context.Quotes
            .AsNoTracking()
            .OrderBy(q => q.Id)
            .AsEnumerable()
            .Select(q =>
            {
                fetched++; // counts rows pulled from the database, before the filter
                return q;
            })
            .Where(q => !q.IsDeleted && q.Author.StartsWith(authorPrefix, StringComparison.Ordinal))
            .Select(q => new QuoteSummary(q.Id, q.Author, q.Text))
            .ToList();

        return new FilterResult(quotes, fetched);
    }

    // 4. Fix: the filter stays in IQueryable until ToListAsync, so it becomes a SQL WHERE.
    //    Rows fetched equals rows returned, because nothing is filtered after materialization.
    public static async Task<FilterResult> ServerSideFilteredAsync(
        ExerciseDbContext context, string authorPrefix, CancellationToken ct = default)
    {
        var quotes = await Projected(context, authorPrefix).ToListAsync(ct);
        return new FilterResult(quotes, quotes.Count);
    }

    public static QuoteSummary ToSummary(Quote quote) => new(quote.Id, quote.Author, quote.Text);

    // A method EF Core cannot translate (it only exists in .NET).
    public static string Describe(string author) => $"<<{author}>>";

    // 5a. Unsupported method in a filter (not the top-level projection): EF Core throws
    //     InvalidOperationException when the query is executed, instead of silently
    //     filtering on the client.
    public static IQueryable<QuoteSummary> UntranslatableFilter(ExerciseDbContext context) =>
        context.Quotes
            .AsNoTracking()
            .Where(q => Describe(q.Author) == "<<Author 042>>")
            .Select(q => new QuoteSummary(q.Id, q.Author, q.Text));

    // 5b. Unsupported method in the final, top-level Select: allowed. SQL selects only the
    //     columns the method needs (Author) and the method runs in .NET on each row.
    public static IQueryable<string> UntranslatableTopLevelProjection(ExerciseDbContext context, string authorPrefix) =>
        context.Quotes
            .AsNoTracking()
            .Where(q => q.Author.StartsWith(authorPrefix))
            .OrderBy(q => q.Id)
            .Select(q => Describe(q.Author));
}
