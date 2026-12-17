using System.Text;
using Microsoft.EntityFrameworkCore;

namespace QueryProjectionExercise;

// Prints the real SQL (from EF Core logging and ToQueryString) and real row counts for each
// requirement. Nothing here is hard-coded output: every number comes from a query that ran.
public static class Demonstrations
{
    public static async Task<string> RunAllAsync(string databaseName, string? environmentName, CancellationToken ct = default)
    {
        var report = new StringBuilder();
        var prefix = QuoteQueries.AuthorPrefix;
        var sensitiveOn = ExerciseContextFactory.IsDevelopment(environmentName);
        report.AppendLine($"Environment: {environmentName ?? "(none)"}; sensitive data logging: {(sensitiveOn ? "ENABLED" : "disabled")}");
        report.AppendLine($"Filter: !IsDeleted && Author.StartsWith(\"{prefix}\"); expected matches: {QuoteQueries.MatchingQuoteCount} of {ExerciseDatabase.QuoteCount}");

        // --- 1 and 2: whole entity vs projection ---
        var wholeLog = new SqlCapture();
        await using var wholeContext = ExerciseContextFactory.Create(databaseName, environmentName, wholeLog);
        var whole = await QuoteQueries.WholeEntity(wholeContext, prefix).ToListAsync(ct);
        var wholeSql = wholeLog.Single();
        var wholeQueryString = QuoteQueries.WholeEntity(wholeContext, prefix).ToQueryString();

        var projectedLog = new SqlCapture();
        await using var projectedContext = ExerciseContextFactory.Create(databaseName, environmentName, projectedLog);
        var projected = await QuoteQueries.Projected(projectedContext, prefix).ToListAsync(ct);
        var projectedSql = projectedLog.Single();
        var projectedQueryString = QuoteQueries.Projected(projectedContext, prefix).ToQueryString();

        var wholeColumns = SqlInspector.SelectedColumns(wholeSql);
        var projectedColumns = SqlInspector.SelectedColumns(projectedSql);
        var sameValues = whole.Select(QuoteQueries.ToSummary).SequenceEqual(projected);

        report.AppendLine().AppendLine("== 1. Original query: whole Quote entities ==");
        report.AppendLine("C#: context.Quotes.AsNoTracking().Where(q => !q.IsDeleted && q.Author.StartsWith(prefix)).OrderBy(q => q.Id).ToListAsync()");
        report.AppendLine("Executed SQL (EF Core LogTo):").AppendLine(wholeSql);
        report.AppendLine("ToQueryString():").AppendLine(wholeQueryString);
        report.AppendLine($"Rows returned: {whole.Count}; selected columns: {wholeColumns.Count} ({string.Join(", ", wholeColumns)})");

        report.AppendLine().AppendLine("== 2. Projected query: DTO with Select() ==");
        report.AppendLine("C#: same query + .Select(q => new QuoteSummary(q.Id, q.Author, q.Text))");
        report.AppendLine("Executed SQL (EF Core LogTo):").AppendLine(projectedSql);
        report.AppendLine("ToQueryString():").AppendLine(projectedQueryString);
        report.AppendLine($"Rows returned: {projected.Count}; selected columns: {projectedColumns.Count} ({string.Join(", ", projectedColumns)})");

        report.AppendLine().AppendLine("== 3. Comparison ==");
        report.AppendLine($"Selected columns: whole entity {wholeColumns.Count} -> projection {projectedColumns.Count}");
        report.AppendLine($"Id/Author/Text identical for all {whole.Count} records: {sameValues}");

        // --- 4: client-side filtering and the fix ---
        var clientLog = new SqlCapture();
        await using var clientContext = ExerciseContextFactory.Create(databaseName, environmentName, clientLog);
        var client = QuoteQueries.ClientSideFiltered(clientContext, prefix);
        var clientSql = clientLog.Single();

        var serverLog = new SqlCapture();
        await using var serverContext = ExerciseContextFactory.Create(databaseName, environmentName, serverLog);
        var server = await QuoteQueries.ServerSideFilteredAsync(serverContext, prefix, ct);
        var serverSql = serverLog.Single();

        report.AppendLine().AppendLine("== 4. Accidental client-side filtering (AsEnumerable before Where) ==");
        report.AppendLine("C#: context.Quotes.AsNoTracking().OrderBy(q => q.Id).AsEnumerable().Where(q => !q.IsDeleted && q.Author.StartsWith(prefix, Ordinal)).Select(...).ToList()");
        report.AppendLine("Executed SQL (EF Core LogTo):").AppendLine(clientSql);
        report.AppendLine($"SQL has a WHERE clause: {SqlInspector.HasWhere(clientSql)}");
        report.AppendLine($"Rows fetched from SQL Server: {client.RowsFetchedFromDatabase}; rows kept by the .NET filter: {client.Quotes.Count}");

        report.AppendLine().AppendLine("== 5. Fix: filter stays in IQueryable until materialization ==");
        report.AppendLine("C#: the projected query from section 2, executed with ToListAsync()");
        report.AppendLine("Executed SQL (EF Core LogTo):").AppendLine(serverSql);
        report.AppendLine($"SQL has a WHERE clause: {SqlInspector.HasWhere(serverSql)}");
        report.AppendLine($"Rows fetched from SQL Server: {server.RowsFetchedFromDatabase}; rows returned: {server.Quotes.Count}");
        report.AppendLine($"Rows fetched: {client.RowsFetchedFromDatabase} -> {server.RowsFetchedFromDatabase} (fetched {client.RowsFetchedFromDatabase - server.RowsFetchedFromDatabase} fewer)");
        report.AppendLine($"Final results identical (same records, same order): {client.Quotes.SequenceEqual(server.Quotes)}");

        // --- 6: unsupported translations ---
        report.AppendLine().AppendLine("== 6. Unsupported LINQ translation ==");
        report.AppendLine("6a. Untranslatable method inside Where(): EF Core throws, it does not fall back to the client.");
        await using var filterContext = ExerciseContextFactory.Create(databaseName, environmentName);
        try
        {
            await QuoteQueries.UntranslatableFilter(filterContext).ToListAsync(ct);
            report.AppendLine("UNEXPECTED: no exception");
        }
        catch (InvalidOperationException ex)
        {
            report.AppendLine($"{ex.GetType().Name}: {ex.Message}");
        }

        report.AppendLine().AppendLine("6b. Untranslatable method in the final top-level Select(): allowed, runs in .NET after the rows arrive.");
        var topLog = new SqlCapture();
        await using var topContext = ExerciseContextFactory.Create(databaseName, environmentName, topLog);
        var labels = await QuoteQueries.UntranslatableTopLevelProjection(topContext, prefix).ToListAsync(ct);
        report.AppendLine("Executed SQL (EF Core LogTo):").AppendLine(topLog.Single());
        report.AppendLine($"Rows: {labels.Count}; first: {labels[0]}");

        return report.ToString();
    }
}
