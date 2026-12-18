# Day 11 — Piece 2: Drop p99 by 10x

## Objective
Make `GET /api/quotes/slow-report` at least 10x faster at p99 than the Piece 1 baseline (mean trial p99
11,909 ms, so the target is <= 1,190.9 ms), same machine, data, response and k6 settings.

## Result (local, k6 v2.4.0, 4 VUs, 120 s, warm-up, 3 trials, SQL logging off)
| | Baseline (Piece 1) | Optimised (final) |
|---|---|---|
| Mean of trial p99 | 11,909.0 ms | **310.4 ms** |
| Mean of trial p50 | 11,322.7 ms | 154.3 ms |
| **p99 improvement (baseline p99 / optimised p99)** | | **38.4x** (target 10x: met) |
| Requests per trial | 44 / 44 / 44 | 2,910 / 2,868 / 3,102 |
| Throughput | 0.355 / 0.355 / 0.347 req/s | 24.2 / 23.9 / 25.8 req/s |
| Error rate | 0 % | 0 % (all checks passed: status 200, `authorCount == 100`) |
| DB commands per request | 101 | **1** |

Optimised trials, p99 per trial: 395.0 / 342.5 / 193.7 ms (p50 154.1 / 156.7 / 152.0 ms). "Mean" is the mean
of the three trial percentiles, as in Piece 1; it is **not** a pooled percentile. Raw data:
`evidence/load/final/`, table: `evidence/performance-comparison.txt`.

**Sample-size limitation.** The baseline p99 comes from only 44 requests per trial, so it is effectively
the slowest request of each trial; the real baseline p99 is uncertain. The optimised trials have ~2,900
requests each, so their p99 is a much better estimate. The 10x target is exceeded with a wide margin
(38x; even the worst optimised trial, 395 ms, is 30x below the baseline mean), so this does not change
the verdict.

**Tail noise.** Trials 1 and 2 had a heavier tail (max 621 / 617 ms) than trial 3 (max 240 ms), while p50 was
stable. API, SQL Server (Docker) and k6 share one laptop, so tails are noisy. Nothing was re-run to get a
better number; these are the first three runs of the final configuration.

**Verified independently** from the raw k6 JSON (not my summary script): baseline trial p99 11,752.536 /
11,873.221 / 12,101.286 ms, mean 11,909.014 ms; optimised 395.046 / 342.517 / 193.718 ms, mean 310.427 ms;
11,909.014 / 310.427 = 38.36x (reported as 38.4x); target 1,190.901 ms.

## Contribution of each change (same k6 settings, same dataset)
| Variant | DB commands | Logical reads | SQL CPU / elapsed | k6 mean p99 | k6 mean p50 | p99 improvement |
|---|---|---|---|---|---|---|
| Baseline N+1, `nvarchar(max)`, no index | 101 | 499,700 (100 per-author queries) + 4,997 | 9,972 ms / 10,441 ms (100 queries) | 11,909.0 ms | 11,322.7 ms | 1x |
| A. Projection only (`GROUP BY`, narrowed column) | 1 | 5,018 | 149 / 150 ms | 263.8 ms | 205.1 ms | 45.1x |
| B. A + filtered covering index (index created by hand, same definition) | 1 | 4,082 | 100–104 / 104–107 ms | 199.0 ms | 152.6 ms | 59.8x |
| Final (index created by the EF migration) | 1 | 4,082 | 104 / 107 ms | 310.4 ms | 154.3 ms | 38.4x |

Reading it honestly:
- **Conclusion: the projection delivers most of the improvement (45x on its own), and the index's independent p99 benefit is inconclusive** (see below).
- **The projection is the 100x-class fix**: one command instead of 101, one scan instead of 101.
- **The index is a secondary gain**: it removes the sort and reads 19 % fewer pages; SQL CPU drops about 30 %
  (150 -> 104 ms median of 20 runs) and k6 p50 drops from 205 to about 153 ms in both index series.
- **p99 with the index is noisy**: series B gave 199 ms, the final series 310 ms with the identical index. The tail
  variance between series is larger than the index's p99 effect, so I do not claim a precise p99 gain from the
  index. Its p50 and SQL-level gain are consistent.
- Series A and B were run to separate the contributions; the final series is the reported result. Raw data for
  all three: `evidence/load/projection-only/`, `evidence/load/projection-plus-index/`, `evidence/load/final/`.

## Implementation summary
- `QuotesApi/Extensions/ProfilingEndpointExtensions.cs`: the N+1 loop is replaced by one
  `GroupBy(Author)` + `OrderBy(Key)` + `Select(Count, Sum, Max)` on `AsNoTracking`. The route, record types,
  ordering, soft-delete filter and the profiling-only/not-Production guard are unchanged.
- `QuoteDbContext`: `Author` gets `HasMaxLength(Quote.MaxAuthorLength)` (200, the existing domain rule) and
  a filtered covering index `IX_Quotes_Author_Active (Author) INCLUDE (Text) WHERE IsDeleted = 0`.
- Migrations, for both providers: `NarrowQuoteAuthor` and `AddQuoteAuthorIndex`.
  The SQL Server `NarrowQuoteAuthor` first runs a guard that throws (error 50010) if any row, soft-deleted
  included, is longer than 200 characters, so data is never truncated silently. The SQLite narrow migration is
  empty (SQLite has no length limit); the SQLite index migration creates the same filtered index.
- Response contract preserved: the baseline and optimised responses are **byte-identical** on the same data
  (8,851 bytes, same SHA-256; `scripts/compare-contract.ps1`, `evidence/response-*.json`).
- `LEN()` ignores trailing spaces but the old code summed C# `Text.Length`; the query uses
  `LEN(Text + N'x') - 1` so `totalTextLength` is exact for legacy rows too (tested on SQL Server).

## Actual SQL (`evidence/ef-sql-one-request.jsonl`, `evidence/ef-sql-summary.txt`)
```sql
SELECT [q].[Author], COUNT(*), COALESCE(SUM(CAST(CAST(LEN([q].[Text] + N'x') AS int) AS bigint) - CAST(1 AS bigint)), CAST(0 AS bigint)), MAX([q].[Id])
FROM [Quotes] AS [q]
WHERE [q].[IsDeleted] = CAST(0 AS bit)
GROUP BY [q].[Author]
ORDER BY [q].[Author]
```
Verified: one request = **1** executed DbCommand (EF command log). Before: 1 authors query + 100 per-author
queries (`evidence/before/ef-sql-summary.txt`). Migration SQL: `evidence/ef-sql-migration-index.txt`.

## Execution plans and statistics (`evidence/plans/*.sqlplan`, `evidence/sql-statistics-*.txt`)
Actual plans (run-time row counts), `SET STATISTICS XML/IO/TIME ON`, warm cache, DOP 1.
| | Before (per-author query x100) | A. Projection only | Final (with index) |
|---|---|---|---|
| Operators (root first) | Filter <- Clustered Index Scan | Sort <- Hash Match <- Clustered Index Scan | Stream Aggregate <- **Index Scan** (`IX_Quotes_Author_Active`) |
| Rows read -> returned | 100,000 -> 973 (x100) | ~100,000 -> 97,298 -> 100 | 97,298 -> 100 |
| Logical reads | 4,997 each, 499,700 total | 5,018 | 4,082 |
| CPU / elapsed | 127 / 138 ms each, 9,972 / 10,441 ms total | 149 / 150 ms | 104 / 107 ms |
| Commands | 101 | 1 | 1 |

Index choice, from the measured plans (`evidence/plans/experiment-*.sqlplan`, `WHY.md`):
- `(Author) INCLUDE (Id)`, filtered: **the optimizer ignored it** (same plan and reads as no index), because the
  query also needs `Text` (for its length). Not shipped.
- `(Author) INCLUDE (Text)`, filtered on `IsDeleted = 0`: **used by the optimizer without any hint**, and because
  it is ordered by `Author` the sort and hash aggregate become a streaming aggregate. Shipped.
- It is an Index **Scan**, which is correct here: every live row must be aggregated, so a seek would be wrong.
  I did not force anything.
- Cost: the index is 4,098 pages (about 32 MB), 82 % of the table size, and every insert/update/delete of a live
  quote now also writes it. See limitations.

## Tests (actual, local, Release)
| Project | Passed | Notes |
|---|---|---|
| Tests.Domain | 29 | unchanged |
| Quotes.Tests.Unit | 345 | unchanged |
| Quotes.Tests.Integration (SQLite) | 484 | +3 new (2 `SlowReportTests`, 1 SQLite migration test; 481 before this piece, by subtraction), 1 test changed |
| Quotes.Tests.SqlServer (real SQL Server 2022) | 33 | +5 new (`SqlServerReportOptimizationTests`) |
| **Total** | **891, 0 failed** | `evidence/regression-output.txt`; Release build 0 warnings, 0 errors |

New and changed tests:
- SQLite `SlowReportTests`: exactly 1 command (was 1 + N), empty data, author with only soft-deleted quotes,
  repeated authors, `LatestQuoteId`, soft-deleted exclusion.
- SQL Server: result equals the original in-memory algorithm (several/repeated authors, soft-deleted rows, a
  legacy row with trailing spaces) with exactly 1 command; migrations produce `nvarchar(200)` and the filtered
  index with `INCLUDE (Text)`; a 201-character author makes the migration fail with the clear message and leaves
  the data and the column unchanged; a 200-character author survives.
- Final verification additions: SQL Server parity with the original DISTINCT + per-author algorithm on Unicode
  (accents, CJK, emoji, `ß`, and surrogate-pair emoji / `𝒳` / `𠜎` inside quote Text, with and without trailing spaces), trailing-space authors/texts and case-variant authors (identical authors, counts,
  lengths, ids, order; no code change needed); SQLite migration test (a 300-character author, soft-deleted and
  Unicode rows survive `Up` and `Down`, filtered index created).
- `DatabaseProviderRegistrationTests`: the SQL Server theory asserted "exactly one migration"; it now asserts the set
  starts with `InitialSqlServer` and contains no SQLite migration (the intent was the isolation of the two sets).
- No targeted mutation run was done.

## Reproduce (Windows PowerShell, repository root; SQL container from Piece 1)
```powershell
.\Day11\piece1\scripts\start-sql.ps1                 # once
.\Day11\piece2\scripts\start-api.ps1                 # optimised, creates QuotesProfilingOptimized via migrations
.\Day11\piece2\scripts\seed.ps1                      # same dataset as Piece 1 (100 authors x 1,000, every 37th deleted)
.\Day11\piece2\scripts\run-trials.ps1 -Label final   # warm-up + 3 trials (API started WITHOUT -LogSql)
.\Day11\piece2\scripts\summarize-trials.ps1 -Folder Day11\piece2\evidence\load\final
.\Day11\piece2\scripts\stop-api.ps1; .\Day11\piece2\scripts\capture-plans.ps1 -Label after-final
# Original implementation and schema (detached worktree of commit f68f29e, QuotesProfiling database):
.\Day11\piece2\scripts\run-baseline.ps1              # then run-trials.ps1 -Label baseline-rerun
.\Day11\piece2\scripts\compare-contract.ps1          # needs baseline on :5098 (run-baseline.ps1 -Urls http://localhost:5098)
```
`QuotesProfiling` keeps the original schema and data (this branch never migrates it); Piece 1 evidence is
unchanged, and `evidence/before/` is a copy of Piece 1's SQL/plan/statistics evidence.
The index experiments are in `evidence/*experiment*`; the SQL used was `CREATE INDEX IX_Quotes_Author_Active ON dbo.Quotes (Author)
INCLUDE (...) WHERE IsDeleted = 0` (run with `sqlcmd -I`, because filtered indexes need QUOTED_IDENTIFIER ON).

## Known limitations
- Local single machine, not CI; shared laptop, so absolute numbers and tails are machine-specific.
- Baseline p99 rests on 44 samples per trial (see above). The baseline was not re-run in this piece; the Piece 1
  numbers are used, as the task requires. Baseline mean p99 is 11,909.0 ms from the raw JSON (Piece 1's README
  rounds it to 11.9067 s from two-decimal values).
- Plans/statistics were captured by running the EF statement directly in SQL Server (warm cache), not from the API.
- Storage and write cost of the covering index (32 MB for 100k rows, one extra write per quote change) was not
  measured for write throughput. If the report is not needed in production, a migration dropping the index and
  keeping the narrowed column still gives most of the gain (variant A, 45x in this test).
- `LEN()` counts UTF-16 code units under the default (non-`_SC`) collation, like C# `Length`, so emoji and other supplementary characters match (tested). A database using a supplementary-character (`_SC`) collation would count them as one and the totals would differ.
- Narrowing needs existing data <= 200 characters; if not, the migration stops and nothing changes.
- `Text` lengths larger than int.MaxValue are not a concern (`Quote.MaxTextLength` is 1,000).

## What I learned / what would break this
See `WHY.md`.
