using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Models;

namespace ChangeTrackerExercise;

// Creates, seeds and drops the isolated exercise databases. The server comes from the
// DAY10_SQL_CONNECTION environment variable (never from source control); the database name
// is always set here, and only names with the exercise prefix can be created or dropped.
public static class ExerciseDatabase
{
    public const string ConnectionVariable = "DAY10_SQL_CONNECTION";
    public const string NamePrefix = "ThinkschoolDay10Piece1";
    public const string BenchmarkName = NamePrefix + "_Benchmark";
    public const int BenchmarkQuoteCount = 10_000;

    private const int SeedBatchSize = 1_000;
    private const int NotesPerNotedQuote = 3;
    private const int NotedQuoteCount = 10;

    public static string ConnectionStringFor(string databaseName)
    {
        if (!databaseName.StartsWith(NamePrefix, StringComparison.Ordinal))
            throw new ArgumentException($"Database name must start with '{NamePrefix}'.", nameof(databaseName));

        var server = Environment.GetEnvironmentVariable(ConnectionVariable);
        if (string.IsNullOrWhiteSpace(server))
            throw new InvalidOperationException(
                $"Set the {ConnectionVariable} environment variable to a SQL Server connection string (without a database).");

        return new SqlConnectionStringBuilder(server) { InitialCatalog = databaseName }.ConnectionString;
    }

    public static DbContextOptions<ExerciseDbContext> OptionsFor(string databaseName) =>
        new DbContextOptionsBuilder<ExerciseDbContext>()
            .UseSqlServer(ConnectionStringFor(databaseName))
            .Options;

    public static ExerciseDbContext CreateContext(string databaseName) => new(OptionsFor(databaseName));

    // Drops and recreates the database, then seeds it. Deterministic: quote i always has
    // Author "Author NNN", the same text and the same owner, and ids are 1..quoteCount
    // because the table is brand new.
    public static async Task RecreateAndSeedAsync(string databaseName, int quoteCount, CancellationToken ct = default)
    {
        await using (var context = CreateContext(databaseName))
        {
            await context.Database.EnsureDeletedAsync(ct);
            await context.Database.EnsureCreatedAsync(ct);
        }

        for (var start = 1; start <= quoteCount; start += SeedBatchSize)
        {
            await using var context = CreateContext(databaseName);
            var end = Math.Min(start + SeedBatchSize - 1, quoteCount);
            for (var i = start; i <= end; i++)
                context.Quotes.Add(BuildQuote(i));
            await context.SaveChangesAsync(ct);
        }

        await using var notes = CreateContext(databaseName);
        for (var quoteId = 1; quoteId <= Math.Min(NotedQuoteCount, quoteCount); quoteId++)
            for (var n = 1; n <= NotesPerNotedQuote; n++)
                notes.Notes.Add(new QuoteNote { QuoteId = quoteId, Body = $"Note {n} for quote {quoteId}" });
        await notes.SaveChangesAsync(ct);
    }

    public static async Task DropAsync(string databaseName, CancellationToken ct = default)
    {
        await using var context = CreateContext(databaseName);
        await context.Database.EnsureDeletedAsync(ct);
    }

    private static Quote BuildQuote(int i)
    {
        // Value throws if the quote was rejected, so a bad seed cannot go unnoticed.
        return Quote.Create($"Author {i % 100:D3}", $"Seed quote number {i:D5}", "seed:day10").Value;
    }
}
