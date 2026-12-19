using Microsoft.Data.SqlClient;

namespace Quotes.Benchmarks;

// Deterministic dataset: the same rows on every run (no NEWID, no RAND; CHECKSUM of the row
// number is a pure function). Written with set-based SQL, so 100,000 rows take seconds.
internal static class Dataset
{
    public const int QuoteCount = 100_000;
    public const int CollectionCount = 2_000;

    // Mix: ~5% Tamil, ~4% emoji, the rest English; lengths 20-400 code points (a list screen sees
    // short and long quotes); ~3% soft-deleted; owners 70% internal, 20% entra, 5% none, 5% other;
    // 2,000 collections of 0-50 distinct quotes each (about 50,000 memberships).
    private const string Sql = """
        ;WITH n AS (
            SELECT TOP (@QuoteCount) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n
            FROM sys.all_objects a CROSS JOIN sys.all_objects b)
        INSERT INTO Quotes (Author, [Text], IsDeleted, OwnerId)
        SELECT
            CONCAT(N'Author ', ABS(CHECKSUM(n, 1)) % 500),
            CASE WHEN n % 20 = 0 THEN LEFT(REPLICATE(N'தமிழ் வாழ்க ', 60), 20 + ABS(CHECKSUM(n, 2)) % 380)
                 WHEN n % 25 = 0 THEN LEFT(REPLICATE(N'Hello world ', 60), 20 + ABS(CHECKSUM(n, 2)) % 380) + N' ' + NCHAR(0xD83D) + NCHAR(0xDE00)
                 ELSE LEFT(REPLICATE(N'The quick brown fox jumps over the lazy dog. ', 60), 20 + ABS(CHECKSUM(n, 2)) % 380) END,
            CASE WHEN n % 33 = 0 THEN 1 ELSE 0 END,
            CASE WHEN n % 20 < 14 THEN CONCAT(N'internal:', n % 50)
                 WHEN n % 20 < 18 THEN CONCAT(N'entra:11111111-1111-1111-1111-111111111111:', CONVERT(nvarchar(36), CAST(CAST(n % 40 AS binary(16)) AS uniqueidentifier)))
                 WHEN n % 20 = 18 THEN NULL
                 ELSE N'other:1' END
        FROM n;

        ;WITH c AS (
            SELECT TOP (@CollectionCount) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS c
            FROM sys.all_objects)
        INSERT INTO Collections (Name, OwnerId, [Version])
        SELECT CONCAT(N'Collection ', c), N'internal:1', CAST(CAST(c AS binary(16)) AS uniqueidentifier) FROM c;

        ;WITH k AS (
            SELECT TOP (50) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS k FROM sys.all_objects),
        pairs AS (
            SELECT col.Id AS CollectionId, 1 + ABS(CHECKSUM(col.Id, k.k)) % @QuoteCount AS QuoteId
            FROM Collections col CROSS JOIN k
            WHERE k.k <= ABS(CHECKSUM(col.Id, 3)) % 51)
        INSERT INTO CollectionItems (CollectionId, QuoteId, AddedAt)
        SELECT CollectionId, QuoteId, '2026-01-01T00:00:00+00:00' FROM pairs GROUP BY CollectionId, QuoteId;

        UPDATE STATISTICS Quotes WITH FULLSCAN;
        UPDATE STATISTICS Collections WITH FULLSCAN;
        UPDATE STATISTICS CollectionItems WITH FULLSCAN;
        """;

    public static async Task SeedAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = Sql;
        command.CommandTimeout = 300;
        command.Parameters.AddWithValue("@QuoteCount", QuoteCount);
        command.Parameters.AddWithValue("@CollectionCount", CollectionCount);
        await command.ExecuteNonQueryAsync(ct);
    }

    public static async Task<string> DescribeAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
              (SELECT COUNT(*) FROM Quotes) AS Quotes,
              (SELECT COUNT(*) FROM Quotes WHERE IsDeleted = 1) AS SoftDeleted,
              (SELECT COUNT(*) FROM Collections) AS Collections,
              (SELECT COUNT(*) FROM CollectionItems) AS Memberships,
              (SELECT COUNT(DISTINCT QuoteId) FROM CollectionItems) AS QuotesInAnyCollection,
              (SELECT AVG(CAST(LEN([Text] + N'.') - 1 AS float)) FROM Quotes) AS AvgTextUnits,
              (SELECT MAX(LEN([Text] + N'.') - 1) FROM Quotes) AS MaxTextUnits
            """;
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return $"Quotes={reader[0]}, SoftDeleted={reader[1]}, Collections={reader[2]}, Memberships={reader[3]}, "
             + $"QuotesInAnyCollection={reader[4]}, AvgTextUtf16Units={reader.GetDouble(5):F1}, MaxTextUtf16Units={reader[6]}";
    }
}
