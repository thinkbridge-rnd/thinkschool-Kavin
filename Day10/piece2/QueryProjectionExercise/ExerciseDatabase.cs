using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Models;

namespace QueryProjectionExercise;

// Creates, seeds and drops the isolated exercise databases. The server comes from the
// DAY10_SQL_CONNECTION environment variable (never from source control); the database name
// is always set here, and only names with the exercise prefix can be created or dropped.
public static class ExerciseDatabase
{
    public const string ConnectionVariable = "DAY10_SQL_CONNECTION";
    public const string NamePrefix = "ThinkschoolDay10Piece2";
    public const string BenchmarkName = NamePrefix + "_Benchmark";
    public const int QuoteCount = 10_000;

    private const int SeedBatchSize = 1_000;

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

    public static ExerciseDbContext CreateContext(string databaseName) =>
        ExerciseContextFactory.Create(databaseName, environmentName: null);

    // Drops and recreates the database, then seeds it. Deterministic: quote i always has
    // Author "Author NNN" (NNN = i % 100), text "Seed quote number NNNNN" and the same owner;
    // ids are 1..quoteCount because the table is brand new. No randomness, no clock.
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
    }

    public static async Task DropAsync(string databaseName, CancellationToken ct = default)
    {
        await using var context = CreateContext(databaseName);
        await context.Database.EnsureDeletedAsync(ct);
    }

    // Value throws if the quote was rejected, so a bad seed cannot go unnoticed.
    private static Quote BuildQuote(int i) =>
        Quote.Create($"Author {i % 100:D3}", $"Seed quote number {i:D5}", "seed:day10").Value;
}
