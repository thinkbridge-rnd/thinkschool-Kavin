# Day 12 Piece 2: When to reach for Dapper

## Objective
Reimplement the Day 12 piece 1 quote summaries read query with Dapper on SQL Server, compare its SQL and timing with the EF Core version, and write down a practical rule for choosing between them. EF Core stays the default: the HTTP endpoint still sends `GetQuoteSummariesQuery`.

## Implementation summary
- `Dapper 2.1.100` added to `QuotesApi.csproj` (latest stable on nuget.org when added; re-check with `dotnet list package --vulnerable`).
- New MediatR query `GetQuoteSummariesDapperQuery` with `GetQuoteSummariesDapperQueryHandler`, returning the same `QuoteSummaryDto`. It is reachable through MediatR only (tests and benchmarks); no endpoint uses it.
- Same page validation (`PaginationRules`), `PreviewLength`, owner prefixes and `_SC` collation as the EF handler. SQL Server only: on another provider it throws `NotSupportedException`. SQLite and the EF path are untouched.
- Connection: the handler borrows the `DbContext`'s own connection (same connection string and pool). If it is closed, Dapper opens it for the one command and closes it afterwards; a test checks this.
- New: `Quotes.Benchmarks` (console app, deliberately not in `QuotesApi.slnx`: CI requires every solution project to be a test project it runs; build it with `dotnet build QuotesApi/Quotes.Benchmarks -c Release`) and `SqlServerDapperParityTests` (13 tests).

## Key source files
- `QuotesApi/Features/Quotes/GetQuoteSummariesDapperQuery.cs` (new)
- `QuotesApi/Features/Quotes/GetQuoteSummariesQuery.cs` (EF, unchanged)
- `QuotesApi/Quotes.Tests.SqlServer/SqlServerDapperParityTests.cs` (new)
- `QuotesApi/Quotes.Benchmarks/` (`Program.cs`, `Dataset.cs`, `SummaryBenchmarks.cs`)

## The two implementations
### EF Core (unchanged, `Project` method)
```csharp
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
```
### Dapper (`GetQuoteSummariesDapperQuery.cs`)
```csharp
using System.Data.Common;
using Dapper;
using MediatR;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Authorization;
using QuotesApi.Data;

namespace QuotesApi.Features.Quotes;

// Day 12 piece 2: the same read model as GetQuoteSummariesQuery, written as hand-tuned SQL for
// Dapper. EF Core stays the default (the HTTP endpoint still sends GetQuoteSummariesQuery); this
// query exists so the two can be compared on the same database. SQL Server only: the SQL uses
// OFFSET/FETCH and the _SC collation, which SQLite does not have.
public sealed record GetQuoteSummariesDapperQuery(int Page, int Size)
    : IRequest<IReadOnlyList<QuoteSummaryDto>>;

public sealed class GetQuoteSummariesDapperQueryHandler(QuoteDbContext db)
    : IRequestHandler<GetQuoteSummariesDapperQuery, IReadOnlyList<QuoteSummaryDto>>
{
    // The page of quotes is cut first (cheap: clustered key order), then the derived columns are
    // computed for those rows only. Text is read under the _SC collation so LEN and SUBSTRING count
    // Unicode code points, as in the EF version. Appending "." keeps trailing spaces in LEN.
    // Every value is a parameter; the only text in the statement is this constant.
    public const string Sql = """
        SELECT
            p.Id                                                  AS Id,
            p.Author                                              AS Author,
            SUBSTRING(p.Text, 1, @PreviewLength)                  AS Preview,
            CAST(CASE WHEN LEN(p.Text + N'.') - 1 > @PreviewLength THEN 1 ELSE 0 END AS bit) AS IsPreviewTruncated,
            CAST(LEN(p.Text + N'.') - 1 AS int)                   AS CharacterCount,
            (SELECT COUNT(*) FROM Collections c
              WHERE EXISTS (SELECT 1 FROM CollectionItems i
                             WHERE i.CollectionId = c.Id AND i.QuoteId = p.Id)) AS CollectionCount,
            CASE WHEN p.OwnerId IS NULL THEN N'unknown'
                 WHEN p.OwnerId LIKE @InternalPattern THEN N'internal'
                 WHEN p.OwnerId LIKE @EntraPattern THEN N'entra'
                 ELSE N'unknown' END                              AS OwnerType
        FROM (
            SELECT q.Id, q.Author, q.OwnerId, q.Text COLLATE Latin1_General_100_CI_AS_SC AS Text
            FROM Quotes AS q
            WHERE q.IsDeleted = 0
            ORDER BY q.Id
            OFFSET @Offset ROWS FETCH NEXT @Size ROWS ONLY
        ) AS p
        ORDER BY p.Id
        """;

    public async Task<IReadOnlyList<QuoteSummaryDto>> Handle(GetQuoteSummariesDapperQuery query, CancellationToken ct)
    {
        if (!PaginationRules.IsValid(query.Page, query.Size))
            throw new ArgumentOutOfRangeException(nameof(query),
                $"Page must be at least 1 and size between 1 and {PaginationRules.MaxSize}.");
        if (!db.Database.IsSqlServer())
            throw new NotSupportedException("The Dapper summaries query is written for SQL Server only.");

        // The DbContext owns the connection (same connection string, pool and lifetime as EF).
        // If it is closed, Dapper opens it for this one command and closes it afterwards.
        DbConnection connection = db.Database.GetDbConnection();
        var parameters = new
        {
            PreviewLength = GetQuoteSummariesQueryHandler.PreviewLength,
            Offset = (query.Page - 1) * query.Size,
            query.Size,
            InternalPattern = OwnerResolver.InternalPrefix + "%",
            EntraPattern = OwnerResolver.EntraPrefix + "%"
        };

        var rows = await connection.QueryAsync<QuoteSummaryDto>(
            new CommandDefinition(Sql, parameters, cancellationToken: ct));
        return rows.AsList();
    }
}
```

## The two SQL texts (page 1, size 10)
EF (`evidence/ef-generated.sql`):
```sql
-- Captured from EF Core 10 for GetQuoteSummariesQuery(page 1, size 10) on SQL Server 2022.
-- Parameters: @p=0, @p1=10
SELECT [q].[Id], [q].[Author], SUBSTRING([q].[Text] COLLATE Latin1_General_100_CI_AS_SC, 0 + 1, 80), CASE
    WHEN CAST(LEN([q].[Text] COLLATE Latin1_General_100_CI_AS_SC + N'.') AS int) - 1 > 80 THEN CAST(1 AS bit)
    ELSE CAST(0 AS bit)
END, CAST(LEN([q].[Text] COLLATE Latin1_General_100_CI_AS_SC + N'.') AS int) - 1, (
    SELECT COUNT(*)
    FROM [Collections] AS [c]
    WHERE EXISTS (
        SELECT 1
        FROM [CollectionItems] AS [c0]
        WHERE [c].[Id] = [c0].[CollectionId] AND [c0].[QuoteId] = [q].[Id])), CASE
    WHEN [q].[OwnerId] IS NULL THEN N'unknown'
    WHEN [q].[OwnerId] LIKE N'internal:%' THEN N'internal'
    WHEN [q].[OwnerId] LIKE N'entra:%' THEN N'entra'
    ELSE N'unknown'
END
FROM [Quotes] AS [q]
WHERE [q].[IsDeleted] = CAST(0 AS bit)
ORDER BY [q].[Id]
OFFSET @p ROWS FETCH NEXT @p1 ROWS ONLY
```
Dapper (`evidence/dapper.sql`):
```sql
-- Constant in GetQuoteSummariesDapperQueryHandler.Sql, bound by Dapper as parameters.
-- Parameters (page 1, size 10): @PreviewLength=80, @Offset=0, @Size=10, @InternalPattern=internal:%, @EntraPattern=entra:%
SELECT
    p.Id                                                  AS Id,
    p.Author                                              AS Author,
    SUBSTRING(p.Text, 1, @PreviewLength)                  AS Preview,
    CAST(CASE WHEN LEN(p.Text + N'.') - 1 > @PreviewLength THEN 1 ELSE 0 END AS bit) AS IsPreviewTruncated,
    CAST(LEN(p.Text + N'.') - 1 AS int)                   AS CharacterCount,
    (SELECT COUNT(*) FROM Collections c
      WHERE EXISTS (SELECT 1 FROM CollectionItems i
                     WHERE i.CollectionId = c.Id AND i.QuoteId = p.Id)) AS CollectionCount,
    CASE WHEN p.OwnerId IS NULL THEN N'unknown'
         WHEN p.OwnerId LIKE @InternalPattern THEN N'internal'
         WHEN p.OwnerId LIKE @EntraPattern THEN N'entra'
         ELSE N'unknown' END                              AS OwnerType
FROM (
    SELECT q.Id, q.Author, q.OwnerId, q.Text COLLATE Latin1_General_100_CI_AS_SC AS Text
    FROM Quotes AS q
    WHERE q.IsDeleted = 0
    ORDER BY q.Id
    OFFSET @Offset ROWS FETCH NEXT @Size ROWS ONLY
) AS p
ORDER BY p.Id
```
The only structural difference: EF has one flat SELECT, so SQL Server may compute the correlated collection count for rows that `OFFSET` later skips. The Dapper SQL cuts the page in a derived table first and computes the derived columns for the page rows only.

## Correctness (real SQL Server 2022, `SqlServerDapperParityTests`)
EF and Dapper are compared as ordered lists with record equality. Covered: empty table, normal quotes, long text (over 80), Unicode (emoji at the 80-character boundary, supplementary letters, Tamil, trailing spaces, via `UnicodeSummaryCases`), collection counts (0, 1, 2; an item whose quote is soft-deleted), soft-deleted quotes hidden, owner kinds (internal, entra, none, other), 7 page/size combinations, a page beyond the data, invalid pagination (page 0, -1, size 0, 101, int overflow; both throw `ArgumentOutOfRangeException`), cancelled token, and exactly one SQL command per operation (EF: command interceptor; Dapper: `SqlConnection` statistics `SelectCount == 1`, `ServerRoundtrips == 1`, no EF commands, no tracked entities).

Benchmark-scale parity (100,000 quotes) is checked before any timing and aborts the run on a difference: `evidence/parity.txt` (all `identical=True`).

## Benchmark methodology
- `Quotes.Benchmarks` starts its own SQL Server 2022 container (same pinned image digest as the test suite, random port, random password, removed at the end), applies the real EF migrations, and seeds a deterministic dataset with set-based SQL (`Dataset.cs`): 100,000 quotes (3,030 soft-deleted; about 5% Tamil, 4% emoji; 20 to 398 UTF-16 units, mean 210), 2,000 collections with 49,998 memberships (29,232 quotes in at least one collection). Statistics were updated with `FULLSCAN`.
- Same database, schema, indexes, dataset, DTO and lifecycle for every method: one new `DbContext` per operation, pooled `SqlClient` connection.
- Four benchmarks: `EfHandler`, `DapperHandler`, and two plain ADO.NET baselines that run the EF SQL and the Dapper SQL, read every column and build no DTO. Handler vs ADO.NET on the same SQL isolates **ORM overhead**; ADO.NET with EF SQL vs ADO.NET with Dapper SQL isolates the **database execution difference**.
- BenchmarkDotNet 0.15.8, 1 launch, 5 warm-up and 30 measured iterations, `MemoryDiagnoser`. Grid: size 10 and 100, page 1 and 10 (offsets 0 to 900).
- Deeper pages are not in BenchmarkDotNet, because EF needs about 25 s per call at offset 4,990. They are timed separately (`offset-scaling.txt`, 3 calls after a warm-up).
- Server-side numbers (`server-execution.txt`): `SET STATISTICS IO, TIME`, 30 runs after 3 warm-up runs (deep page: 3 after 1), warm buffer cache, SQL Server's 1 ms counters. Actual plans: `evidence/plans/*.sqlplan`.

### Evidence provenance
`benchmarkdotnet/*` (single launch), `plans/*`, `server-execution.txt` and `offset-scaling.txt` come from the one full run. `ef-generated.sql`, `dapper.sql`, `parity.txt` and `environment.txt` were regenerated by a later `--evidence-only` run (same code and dataset; identical content except the date in `environment.txt`). That later manual run confirmed parity (`parity.txt`, six scenarios, 100,000 quotes) but did not finish: it stopped after writing `environment.txt`, so it did not overwrite the plans, server numbers, scaling or BenchmarkDotNet files, which are the originals from the full run.

### Environment (`evidence/environment.txt`)
Windows 11 host, AMD Ryzen 5 7430U (12 logical cores), .NET 10.0.16, Docker Desktop (WSL2 VM, 7.4 GB), SQL Server 2022 CU27 (16.0.4315.2) Developer on Ubuntu 22.04, no container limits, database collation `SQL_Latin1_General_CP1_CI_AS`. A laptop, not a server: absolute numbers will differ elsewhere.

## Results (BenchmarkDotNet, raw: `evidence/benchmarkdotnet/`)
```
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10251)
AMD Ryzen 5 7430U with Radeon Graphics 2.30GHz, 1 CPU, 12 logical and 6 physical cores
.NET SDK 10.0.404
  [Host]        : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  LaunchCount=1 : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3

Job=LaunchCount=1  MinIterationTime=100ms  IterationCount=30  
LaunchCount=1  WarmupCount=5
```

| Method              | Size | Page | Mean        | Error     | StdDev    | Median      | P95         | Ratio | RatioSD | Allocated | Alloc Ratio |
|-------------------- |----- |----- |------------:|----------:|----------:|------------:|------------:|------:|--------:|----------:|------------:|
| AdoNetWithDapperSql | 10   | 1    |    55.90 ms |  1.347 ms |  2.016 ms |    55.01 ms |    59.84 ms |  0.93 |    0.06 |  11.48 KB |        0.08 |
| AdoNetWithEfSql     | 10   | 1    |    57.37 ms |  2.254 ms |  3.374 ms |    55.88 ms |    63.43 ms |  0.96 |    0.07 |   9.89 KB |        0.07 |
| DapperHandler       | 10   | 1    |    59.20 ms |  2.706 ms |  4.050 ms |    57.42 ms |    65.74 ms |  0.99 |    0.08 |  84.63 KB |        0.60 |
| EfHandler           | 10   | 1    |    59.99 ms |  2.160 ms |  3.166 ms |    59.60 ms |    65.51 ms |  1.00 |    0.07 | 141.23 KB |        1.00 |
|                     |      |      |             |           |           |             |             |       |         |           |             |
| AdoNetWithDapperSql | 10   | 10   |    53.38 ms |  0.700 ms |  0.982 ms |    53.12 ms |    55.11 ms |  0.10 |    0.00 |  11.35 KB |        0.08 |
| DapperHandler       | 10   | 10   |    53.86 ms |  0.689 ms |  0.988 ms |    53.77 ms |    55.33 ms |  0.11 |    0.00 |  84.38 KB |        0.59 |
| AdoNetWithEfSql     | 10   | 10   |   504.20 ms |  4.537 ms |  6.360 ms |   501.44 ms |   517.39 ms |  0.99 |    0.01 |   9.84 KB |        0.07 |
| EfHandler           | 10   | 10   |   509.21 ms |  2.460 ms |  3.449 ms |   509.84 ms |   514.38 ms |  1.00 |    0.01 |  142.7 KB |        1.00 |
|                     |      |      |             |           |           |             |             |       |         |           |             |
| AdoNetWithEfSql     | 100  | 1    |   501.79 ms |  1.810 ms |  2.596 ms |   501.19 ms |   506.18 ms |  0.99 |    0.01 |  64.42 KB |        0.30 |
| AdoNetWithDapperSql | 100  | 1    |   504.87 ms |  2.693 ms |  3.775 ms |   504.25 ms |   512.20 ms |  1.00 |    0.01 |  66.02 KB |        0.31 |
| DapperHandler       | 100  | 1    |   505.41 ms |  3.800 ms |  5.202 ms |   503.39 ms |   516.58 ms |  1.00 |    0.01 | 122.43 KB |        0.57 |
| EfHandler           | 100  | 1    |   506.56 ms |  3.143 ms |  4.606 ms |   505.45 ms |   514.36 ms |  1.00 |    0.01 | 216.27 KB |        1.00 |
|                     |      |      |             |           |           |             |             |       |         |           |             |
| DapperHandler       | 100  | 10   |   505.34 ms |  4.583 ms |  6.573 ms |   503.27 ms |   517.89 ms |  0.10 |    0.00 | 122.63 KB |        0.57 |
| AdoNetWithDapperSql | 100  | 10   |   536.01 ms | 10.366 ms | 14.867 ms |   536.84 ms |   555.08 ms |  0.11 |    0.00 |  66.21 KB |        0.31 |
| AdoNetWithEfSql     | 100  | 10   | 4,964.83 ms | 20.093 ms | 27.503 ms | 4,959.13 ms | 5,027.30 ms |  0.99 |    0.02 |  64.71 KB |        0.30 |
| EfHandler           | 100  | 10   | 5,025.39 ms | 60.835 ms | 79.102 ms | 5,003.21 ms | 5,180.87 ms |  1.00 |    0.02 | 215.45 KB |        1.00 |

Read these as measurements, not claims:
- At offset 0 (page 1) the two handlers are within noise of each other (size 10: 59.2 vs 60.0 ms; size 100: 505.4 vs 506.6 ms; error bars overlap).
- Database time is dominated by the correlated collection count: `CollectionItems` has no index on `QuoteId`, so each quote on the page scans the table (about 360 logical reads per quote, for both SQL texts).
- With an offset, EF's SQL does that scan for the skipped rows too: page 10, size 100 took about 5.0 s with EF and 0.5 s with Dapper. The ADO.NET baselines (4.96 s and 0.54 s) show the gap comes from the SQL text, not from Dapper being a faster mapper.
- Allocation per call: EF 141 to 216 KB, Dapper 85 to 122 KB, plain ADO.NET 10 to 66 KB.

### Query shape vs ORM overhead (derived from the table above, mean ms)
**ORM overhead** = handler minus plain ADO.NET running the same SQL (small, and often inside the error bars):

| size, page | EF handler - ADO.NET (EF SQL) | Dapper handler - ADO.NET (Dapper SQL) |
|---|---|---|
| 10, 1 | +2.6 | +3.3 |
| 10, 10 | +5.0 | +0.5 |
| 100, 1 | +4.8 | +0.5 |
| 100, 10 | +60.6 (1.2% of 5 s; error is +/-61) | -30.7 (the ADO.NET baseline is noisy: StdDev 14.9) |

**Query-shape effect** = plain ADO.NET with the EF SQL minus plain ADO.NET with the Dapper SQL, which involves no ORM at all: 0 at page 1 (within noise), -451 ms at size 10 / page 10 (504.2 vs 53.4), -4,429 ms at size 100 / page 10 (4,964.8 vs 536.0). So the large improvement is a SQL-shape improvement; the ORM accounts for a few ms and for roughly 55 to 95 KB of allocation.

Server side (`server-execution.txt`, median of runs; EF vs Dapper):

| page, size | logical reads | CPU ms | elapsed ms |
|---|---|---|---|
| 1, 10 | 3,621 vs 3,621 | 49 vs 50 | 50 vs 50 |
| 10, 10 | 36,268 vs 3,646 | 502 vs 49 | 506 vs 50 |
| 1, 100 | 36,268 vs 36,268 | 498 vs 499 | 499 vs 500 |
| 10, 100 | 363,215 vs 36,489 | 4,976 vs 503 | 4,977 vs 505 |
| 500, 10 | 1,815,946 vs 3,996 | 24,932 vs 58 | 24,939 vs 60 |

Offset scaling, size 10, wall clock per call (`offset-scaling.txt`):

```
Wall-clock ms per call by page offset (size 10), 3 calls each after one warm-up call: min / median / max
offset      0: ef     52 /     53 /     57   dapper     51 /     52 /     57
offset     90: ef    503 /    507 /    508   dapper     52 /     52 /     55
offset    490: ef   2493 /   2499 /   2514   dapper     52 /     52 /     53
offset    990: ef   4978 /   4998 /   5010   dapper     51 /     51 /     51
offset   2490: ef  12443 /  12482 /  12678   dapper     51 /     52 /     54
offset   4990: ef  24924 /  24930 /  25019   dapper     52 /     53 /     53
```

## Repeated run: 3 launches (`evidence/benchmarkdotnet-launches-3/`)
The first run above is one launch (one process per benchmark). To check it is repeatable, the whole benchmark was run again with 3 launches (`--launch-count 3`: each benchmark in 3 fresh processes, each with 5 warm-up and 30 measured iterations; BenchmarkDotNet pools the 90 measurements). Same container image, dataset and parity check. It was a separate run, so the container and data were created again.

```
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10251)
AMD Ryzen 5 7430U with Radeon Graphics 2.30GHz, 1 CPU, 12 logical and 6 physical cores
.NET SDK 10.0.404
  [Host]        : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  LaunchCount=3 : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3

Job=LaunchCount=3  MinIterationTime=100ms  IterationCount=30  
LaunchCount=3  WarmupCount=5
```

| Method              | Size | Page | Mean        | Error      | StdDev     | Median      | P95         | Ratio | RatioSD | Allocated | Alloc Ratio |
|-------------------- |----- |----- |------------:|-----------:|-----------:|------------:|------------:|------:|--------:|----------:|------------:|
| AdoNetWithEfSql     | 10   | 1    |    52.45 ms |   0.340 ms |   0.929 ms |    52.22 ms |    53.90 ms |  0.96 |    0.03 |   9.89 KB |        0.07 |
| AdoNetWithDapperSql | 10   | 1    |    52.93 ms |   0.433 ms |   1.178 ms |    52.76 ms |    55.10 ms |  0.96 |    0.03 |  11.48 KB |        0.08 |
| DapperHandler       | 10   | 1    |    53.83 ms |   0.486 ms |   1.313 ms |    53.53 ms |    55.94 ms |  0.98 |    0.03 |  84.59 KB |        0.60 |
| EfHandler           | 10   | 1    |    54.92 ms |   0.494 ms |   1.368 ms |    54.79 ms |    57.27 ms |  1.00 |    0.03 | 141.66 KB |        1.00 |
|                     |      |      |             |            |            |             |             |       |         |           |             |
| DapperHandler       | 10   | 10   |    53.84 ms |   0.460 ms |   1.281 ms |    53.73 ms |    55.99 ms |  0.11 |    0.00 |   84.5 KB |        0.59 |
| AdoNetWithDapperSql | 10   | 10   |    54.69 ms |   0.400 ms |   1.095 ms |    54.45 ms |    56.73 ms |  0.11 |    0.00 |  11.35 KB |        0.08 |
| EfHandler           | 10   | 10   |   501.71 ms |   1.646 ms |   4.505 ms |   500.87 ms |   509.47 ms |  1.00 |    0.01 | 143.26 KB |        1.00 |
| AdoNetWithEfSql     | 10   | 10   |   509.50 ms |   6.397 ms |  17.402 ms |   502.07 ms |   544.17 ms |  1.02 |    0.04 |   9.84 KB |        0.07 |
|                     |      |      |             |            |            |             |             |       |         |           |             |
| AdoNetWithDapperSql | 100  | 1    |   508.51 ms |   2.763 ms |   7.181 ms |   505.66 ms |   520.25 ms |  0.90 |    0.18 |  67.14 KB |        0.31 |
| AdoNetWithEfSql     | 100  | 1    |   545.13 ms |  13.331 ms |  35.584 ms |   541.97 ms |   634.30 ms |  0.96 |    0.20 |  65.44 KB |        0.30 |
| DapperHandler       | 100  | 1    |   570.97 ms |  35.621 ms |  95.080 ms |   527.91 ms |   742.84 ms |  1.01 |    0.26 | 122.99 KB |        0.57 |
| EfHandler           | 100  | 1    |   611.79 ms |  85.447 ms | 231.010 ms |   520.38 ms | 1,091.10 ms |  1.08 |    0.47 | 217.15 KB |        1.00 |
|                     |      |      |             |            |            |             |             |       |         |           |             |
| DapperHandler       | 100  | 10   |   528.53 ms |   1.643 ms |   4.357 ms |   527.96 ms |   535.92 ms |  0.10 |    0.00 | 123.13 KB |        0.55 |
| AdoNetWithDapperSql | 100  | 10   |   590.79 ms |  12.775 ms |  34.970 ms |   581.76 ms |   666.36 ms |  0.11 |    0.01 |  67.23 KB |        0.30 |
| EfHandler           | 100  | 10   | 5,211.49 ms |  43.157 ms | 116.676 ms | 5,223.96 ms | 5,352.98 ms |  1.00 |    0.03 | 223.51 KB |        1.00 |
| AdoNetWithEfSql     | 100  | 10   | 5,642.68 ms | 151.035 ms | 405.747 ms | 5,550.31 ms | 6,633.32 ms |  1.08 |    0.08 |   65.6 KB |        0.29 |

- The conclusion is unchanged: at page 1 the handlers are within noise (size 10: 54.9 ms EF vs 53.8 ms Dapper); at page 10 EF is about 9 to 10 times slower (size 10: 501.7 vs 53.8 ms; size 100: 5,211 vs 529 ms) and the ADO.NET baselines with each SQL text show the same split, so it is the SQL shape.
- The size 100 / page 1 rows are noisy in this run (StdDev 95 ms Dapper, 231 ms EF; P95 up to 1.1 s), probably other load on the laptop during one launch. Nothing should be concluded from those two rows; the single-launch run measured 505 vs 507 ms with StdDev 5 ms.
- Allocation per call is stable across runs: EF 142 to 224 KB, Dapper 85 to 123 KB, plain ADO.NET 10 to 67 KB.
- Run-to-run variation in the means for the stable rows is 2 to 9% (for example EF size 100 / page 10: 5,025 ms vs 5,211 ms), so differences under about 10% between the handlers at the same offset are not meaningful.

## When to choose Dapper instead of EF
Default to EF Core: it gives migrations, the domain model, change tracking and LINQ checked at compile time, and for this query it costs a few milliseconds and about 55 to 95 KB more allocation per call, which rarely matters (see the overhead table above). Reach for Dapper only when a specific read path has a measured problem that you cannot fix inside EF with reasonable effort: you need SQL whose shape EF will not generate (a derived table that pages first, hints, window functions, provider-specific collations), you have an execution plan or benchmark showing the difference, and the query is a read that returns a DTO (never writes or tracked entities). Keep the Dapper query next to its EF twin, behind the same MediatR contract, with a parity test on the real database. Before adopting it, check whether the cause is the data model: here, an index on `CollectionItems(QuoteId)` would help both versions; it was not added because this assessment compares on identical schemas.

## What I learned
- The big difference came from the shape of the SQL, not from Dapper being "faster than EF". The ADO.NET baselines show it: the same SQL costs the same through EF, Dapper or raw ADO.NET, to within a few milliseconds.
- `OFFSET` in a flat SELECT with a correlated subquery does not guarantee the subquery runs only for the returned rows.
- Compare ordered results on the real database before timing anything. A fast query that returns different rows is a bug.

## What could break this
- Changing the DTO or the EF projection without updating the Dapper SQL: only the parity tests catch it (they run in the SQL Server CI job).
- Dapper maps `QuoteSummaryDto` by constructor parameter names and types; renaming a column alias breaks it at runtime, not at compile time.
- The Dapper SQL uses `OFFSET/FETCH` and `COLLATE ..._SC`: SQL Server 2012+ only.
- Adding a column or query filter to `Quote` or `Collection`: EF picks it up automatically, the hand-written SQL does not.
- The command uses the `DbContext`'s connection but does not pass `transaction:`; fine for a read, wrong if a caller needs to read inside its own open transaction.

## Known limitations
- Single machine, laptop CPU, Docker Desktop VM; one dataset shape; warm cache only; no concurrent load.
- Server times have 1 ms resolution.
- The Dapper handler is not wired to an endpoint. The EF endpoint keeps the deep-page slowness described above; fixing it (paging in a subquery in EF, or an index on `CollectionItems(QuoteId)`) is a separate change that needs your approval.
- Percentiles come from 30 iterations, so P95 is an estimate from few samples.
- BenchmarkDotNet grid stops at page 10 for the reason above.

## Test results (local, Release)
| Project | Passed | Line / branch coverage (that run) |
|---|---|---|
| Quotes.Tests.Unit | 345 | 18.5% / 53.3% |
| Tests.Domain | 29 | 3.2% / 8.2% |
| Quotes.Tests.Integration (SQLite) | 512 | 81.0% / 86.1% |
| Quotes.Tests.SqlServer (SQL Server 2022) | 54 | 52.6% / 46.0% |
| **Total** | **940** | |

Baseline was 926 (345 + 29 + 511 + 41); this piece adds 13 SQL Server tests and 1 SQLite test (`DapperSummaries_OnSqlite_ThrowsNotSupportedWithoutExecutingSql`). The per-project figures are not additive (each loads the shared API assembly). Counts were confirmed with `.github/scripts/check_trx.py` (executed equals passed in every project).

**Combined QuotesApi coverage, CI method** (the four Cobertura reports merged with ReportGenerator 5.6.3, `-assemblyfilters:+QuotesApi`, then `.github/scripts/check_coverage.py`): **98.40% line (3,712 of 3,772), 94.7% branch (491 of 518)**, against the 70% gate. `GetQuoteSummariesDapperQueryHandler`: 100% line, 75% branch (the report does not say which branch is missed; not investigated). Local run. CI results for this branch are listed in the pull request, not here.

## Verification commands
Saved test output: `evidence/test-results.txt` (per-project TRX counts, merged coverage).

```bash
dotnet restore QuotesApi.slnx
dotnet build QuotesApi.slnx --configuration Release --no-restore
dotnet test QuotesApi/Quotes.Tests.Unit -c Release --no-build
dotnet test QuotesApi/Tests.Domain -c Release --no-build
dotnet test QuotesApi/Quotes.Tests.Integration -c Release --no-build
dotnet test QuotesApi/Quotes.Tests.SqlServer -c Release --no-build   # needs Docker
dotnet build QuotesApi/Quotes.Benchmarks -c Release   # not part of the solution
# full benchmark (about 22 minutes, needs Docker, rewrites Day12/piece2/evidence):
cd QuotesApi && dotnet run -c Release --project Quotes.Benchmarks
# three launches, results only in evidence/benchmarkdotnet-launches-3 (about 35 minutes):
cd QuotesApi && dotnet run -c Release --project Quotes.Benchmarks -- --launch-count 3
# faster: setup, parity, SQL, plans and server numbers only
cd QuotesApi && dotnet run -c Release --project Quotes.Benchmarks -- --evidence-only
```
