# Day 10 Piece 2 — EF Core query translation and projections

## Objective

Show, with real SQL and real row counts, (1) what a DTO projection changes in the SQL, (2) how
`AsEnumerable()` silently moves a filter to the client and how to fix it, and (3) how EF Core
handles LINQ it cannot translate. Local only; no CI run is claimed.

## Implementation summary

Standalone exercise, nothing in `QuotesApi/`, `QuotesApi.slnx`, CI or `Day10/piece1` changed.

- `QueryProjectionExercise/` console app (`demo`, `bench`) reusing the real `Quote` entity (5 columns: `Id, Author, Text, IsDeleted, OwnerId`), EF Core 10 and the existing Docker SQL Server (`thinkschool-sql`, `mssql/server:2022-latest`).
- `QueryProjectionExercise.Tests/` 21 xUnit tests against real SQL Server.
- Isolated databases only: `ThinkschoolDay10Piece2_Demo`, `..._Benchmark`, `..._Test_<guid>`. `ExerciseDatabase` rejects any other name (tested). The server comes from `DAY10_SQL_CONNECTION` (never committed).
- Seed: 10,000 deterministic quotes (`Author {i%100:D3}`, `Seed quote number {i:D5}`), no randomness.
- Logging: `LogTo` on `RelationalEventId.CommandExecuted` captures the executed SQL; `ToQueryString()` is shown next to it.
- `ToQueryString()` is **not** covered by that setting: it always renders parameter values (`DECLARE @authorPrefix_startswith nvarchar(4000) = N'Author 04%'` in `evidence/demo-output.txt`, a Production run), while the `LogTo` output shows `'?'`. Treat `ToQueryString()` output as sensitive and do not write it to production logs.
- `EnableSensitiveDataLogging()` is called only when the caller passes exactly `"Development"` (`ExerciseContextFactory`). The demo defaults to `Production`.

## Key source files

`QuoteQueries.cs` (all queries), `ExerciseContextFactory.cs` (logging, environment rule), `SqlCapture.cs` (log capture, column/WHERE inspection), `Demonstrations.cs` (evidence printer), `QuoteBenchmarks.cs`.

## Queries and actual SQL

Filter for every query: `!IsDeleted && Author.StartsWith("Author 04")` (1,000 of 10,000 rows), `ORDER BY Id`, `AsNoTracking()`.

**Original (whole entity)**

```csharp
context.Quotes.AsNoTracking()
    .Where(q => !q.IsDeleted && q.Author.StartsWith(authorPrefix))
    .OrderBy(q => q.Id);
```
```sql
SELECT [q].[Id], [q].[Author], [q].[IsDeleted], [q].[OwnerId], [q].[Text]
FROM [Quotes] AS [q]
WHERE [q].[IsDeleted] = CAST(0 AS bit) AND [q].[Author] LIKE @authorPrefix_startswith ESCAPE N'\'
ORDER BY [q].[Id]
```

**Projected (DTO)**

```csharp
// same query, then:
.Select(q => new QuoteSummary(q.Id, q.Author, q.Text));
```
```sql
SELECT [q].[Id], [q].[Author], [q].[Text]
FROM [Quotes] AS [q]
WHERE [q].[IsDeleted] = CAST(0 AS bit) AND [q].[Author] LIKE @authorPrefix_startswith ESCAPE N'\'
ORDER BY [q].[Id]
```

| | Whole entity | Projection |
|---|---|---|
| Selected columns | 5 | 3 |
| Rows returned | 1,000 | 1,000 |
| `Id/Author/Text` identical | — | yes, all 1,000 (test + demo) |

Full output including `ToQueryString()`: `evidence/demo-output.txt`. With `--environment Development` the log shows the parameter value (`@authorPrefix_startswith='Author 04%'`); otherwise it shows `'?'` (`evidence/demo-output-development.txt`).

## Accidental client-side filtering and the fix

```csharp
// Wrong: AsEnumerable() ends the SQL query; Where runs in .NET.
context.Quotes.AsNoTracking().OrderBy(q => q.Id)
    .AsEnumerable()
    .Where(q => !q.IsDeleted && q.Author.StartsWith(authorPrefix, StringComparison.Ordinal))
    .Select(q => new QuoteSummary(q.Id, q.Author, q.Text)).ToList();
```
```sql
SELECT [q].[Id], [q].[Author], [q].[IsDeleted], [q].[OwnerId], [q].[Text]
FROM [Quotes] AS [q]
ORDER BY [q].[Id]
```

The fix is the projected query above, executed with `ToListAsync()`; the `WHERE` is now in the SQL.

| | Client-side (wrong) | Server-side (fixed) |
|---|---|---|
| SQL has `WHERE` | no | yes |
| Rows fetched from SQL Server | **10,000** | **1,000** |
| Rows in final result | 1,000 | 1,000 |
| Same records, same order | yes | yes |

Rows fetched for the wrong version are counted by a `Select` placed before the `Where` (`FilterResult.RowsFetchedFromDatabase`).

## Unsupported LINQ translation (modern EF Core)

Since EF Core 3.0 a query is never silently split into a server part and a hidden client part:

- **Untranslatable expression in `Where`/`OrderBy`/`Join` etc.** — EF Core throws `InvalidOperationException` ("The LINQ expression ... could not be translated ...") when the query runs. Fix it by rewriting the predicate, mapping a SQL function, or calling `AsEnumerable()`/`ToList()` **explicitly** (and accepting the cost). Demo 6a shows the exact message.
- **Untranslatable method in the final top-level `Select`** — allowed. EF Core translates what it can, selects only the columns the method needs, and runs the method in .NET per row. Demo 6b: SQL is `SELECT [q].[Author] ... WHERE ... LIKE ...`, then `Describe()` runs on the client. Only the last projection gets this; the same method inside a `Where` throws.

The danger shown in this piece is the explicit escape hatch: `AsEnumerable()` compiles and runs without any error, it just fetches everything.

## Performance (BenchmarkDotNet, two runs)

Whole entity vs projection, same filter, fresh context per call, `AsNoTracking`, 5 warm-up + 20 iterations, 1,000 rows returned. Equivalence of results is verified in `GlobalSetup` before measuring. Percentages are calculated from the raw log means and the displayed KB values (`evidence/summary-calculation.txt`); BenchmarkDotNet does not export exact allocated bytes.

| Run | Method | Mean | StdDev | Allocated (managed) | Time reduction | Allocation reduction |
|---|---|---:|---:|---:|---:|---:|
| 1 (`evidence/benchmark-artifacts/`) | Whole entity (5 columns) | 16.287 ms | 0.263 ms | 763.5 KB | | |
| | DTO projection (3 columns) | 15.850 ms | 0.272 ms | 667.13 KB | 2.68% | 12.62% |
| 2 (`evidence/benchmark-artifacts-run2-manual/`, started manually by the author) | Whole entity (5 columns) | 16.640 ms | 0.175 ms | 763.53 KB | | |
| | DTO projection (3 columns) | 15.806 ms | 0.710 ms | 666.71 KB | 5.01% | 12.68% |

Run 1 raw output: `evidence/benchmark-raw-output.txt`. Run 2 was run by the author in a separate shell; its artifacts were copied from a temp folder and sanitized, and I only summarised them. The first run was not overwritten.

Reading: allocations are consistently about 12.6-12.7% lower; time is 2.7% to 5.0% lower, which varies between runs, and in run 2 the projection's StdDev (0.710 ms) is four times the baseline's, so the time gain is small and not precisely measured. Do not quote a single time figure.

Limitations: two runs on one machine; SQL Server in Docker on localhost (no network latency, warm cache); allocations are managed memory only; `Quote` is a narrow entity with short strings, so the gain would be larger for wide rows; the client-side vs server-side filter was not benchmarked (its evidence is row counts: 10,000 vs 1,000, not time).

## Tests

Local run against SQL Server 2022 in Docker (`evidence/exercise-tests.txt`): **21 passed, 0 failed** — seed count (10,000, deterministic), whole/DTO equivalence, projected SQL columns, `ToQueryString` columns, client/server equivalence, client-side fetches all rows with no `WHERE`, server-side `WHERE` present, sensitive logging off for `null`/`""`/`Production`/`Staging`/`development`, on for `Development`, parameter values hidden/shown in the log, untranslatable `Where` throws, top-level `Select` works, plus 4 DB-free helper tests.

Manual verification by the author (reported, not re-run by me): Release build succeeded, the Production and Development demonstrations passed, and all 21 exercise tests passed.

Targeted mutation checks (`evidence/mutation-check.txt`, both reverted): adding `OwnerId` to the projection failed 3 tests; making `IsDevelopment` always true failed 6 tests.

Regression (`evidence/regression-tests.txt`, local, Release build 0 warnings/0 errors), first run: `Tests.Domain` 29/29, `Quotes.Tests.Unit` 345/345, `Quotes.Tests.Integration` 476/477. The one failure is `RealNetworkResilienceTests.CallerCancellation_StopsTheRealRequest_WithoutRetryOrCircuitFailure` (message "Expected: 1, Actual: 0").

Follow-up investigation (appended to the same evidence file; the first results are kept):
- The test is **intermittent**, on both this branch (1 failed / 7 passed in 8 runs) and the clean baseline `d02243d` in a temporary worktree (3 failed / 5 passed in 8 runs, plus 1 failure in a first batch of 3). The "5 of 5 failed" in the first series was not representative.
- This is consistent with a **timing race**: the test cancels after a fixed 150 ms and then asserts that the server saw the request; the server records it only when its handler runs, so a slow first connection or JIT warm-up leaves the count at 0. This comes from reading the code; I did not prove it with a fix.
- **Not fixed in this branch**: it is unrelated to Piece 2, and no application code, existing tests, Piece 1 or CI were changed.
- During the investigation `git fetch origin main` failed (an invalid revision in my command, not a network problem), so the remote was not checked then. Before submission `git fetch origin` succeeded and `origin/main` is `d02243d`, the same commit as the clean baseline and this branch's merge base: no conflicts.
- `Quotes.Tests.SqlServer` (Testcontainers): **28/28 passed**. Piece 2: **21/21 passed**.
- Last full regression across all suites: **899 passed, 1 failed** (900 total = 29 + 345 + 476 + 28 + 21, with the 1 failure in `Quotes.Tests.Integration`).

**Outside CI (locally verified only, no GitHub CI run):** the new test project needs a real SQL Server and `DAY10_SQL_CONNECTION`, so it is **not** in `QuotesApi.slnx` (CI has no server for it and its "every test project is run" check would fail), same as Piece 1. Without the variable the tests fail with a clear message; they are not skipped.

## Reproduce

```powershell
docker start thinkschool-sql
$env:DAY10_SQL_CONNECTION = "Server=127.0.0.1,1435;User Id=sa;Password=<your SA password>;TrustServerCertificate=True;Encrypt=False"
dotnet build Day10/piece2/QueryProjectionExercise.Tests -c Release
dotnet test  Day10/piece2/QueryProjectionExercise.Tests -c Release --no-build
dotnet run -c Release --project Day10/piece2/QueryProjectionExercise -- demo
dotnet run -c Release --project Day10/piece2/QueryProjectionExercise -- demo --environment Development
dotnet run -c Release --project Day10/piece2/QueryProjectionExercise -- bench --artifacts Day10/piece2/evidence/benchmark-artifacts --exporters markdown csv
```

Evidence was sanitized: user and repository paths replaced by `<USER_HOME>`/`<REPO>`/`<TEMP>`; no credentials are printed by any command. All data is synthetic.

## Known limitations

- Two benchmark runs on one machine, SQL Server on localhost; the time gain varied (2.68% vs 5.01%). The projection gain is small because `Quote` is narrow (5 short columns); it grows with wide or large columns.
- `SelectedColumns` is a simple parser for these single-table `SELECT`s (no commas inside expressions).
- The client-side version uses `StringComparison.Ordinal`, SQL `LIKE` uses the database collation (case-insensitive by default). They agree on this seed data but could differ for mixed-case input — a real behavioural risk of moving filters to the client.
- Sensitive data logging on is a risk by itself: parameter values appear in logs. Only enable it deliberately, never in production.
- The application's soft-delete query filter is not used; `ExerciseDbContext` has no global filter, so the SQL shows exactly the stated predicate.

## What would break this

Removing the prefix check in `ExerciseDatabase` (could touch real databases); changing `IsDevelopment` to a case-insensitive or default-true rule (sensitive values in logs); an EF Core upgrade that changes SQL shape (the regex in the `WHERE` test); a collation change that makes client and server filters disagree.
