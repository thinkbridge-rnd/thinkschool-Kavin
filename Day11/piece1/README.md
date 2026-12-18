# Day 11 — Piece 1: Profile a slow endpoint (baseline)

## Objective
Add a deliberately slow `GET /api/quotes/slow-report`, then measure and explain *why* it is slow.
**Baseline only: nothing is optimised in this piece.**

## Implementation summary
- `QuotesApi/Extensions/ProfilingEndpointExtensions.cs`: the endpoint. Mapped only when
  `Profiling:EnableSlowReport=true` (absent = off) and it throws at startup if that is set in the
  Production environment. Wired in `Program.cs` with `app.MapProfilingEndpoints()`.
- The endpoint reads the distinct authors (1 query), then loads **all rows of each author in a
  separate query** (N queries) and totals them in memory. There is no `Authors` table, so "authors" are
  the distinct `Quotes.Author` values. The soft-delete filter applies. No `Task.Delay` anywhere.
- Isolated database `QuotesProfiling` in its own SQL Server 2022 container (same pinned image as the
  SqlServer tests), created by the real EF migrations. Existing indexes and other pieces are untouched.
- Seed: 100 authors x 1,000 quotes = 100,000 rows (`scripts/seed.sql`); every 37th row is soft-deleted
  → 97,298 visible, 972–973 per author (`evidence/seed-verification.txt`).
- Tests: `QuotesApi/Quotes.Tests.Integration/SlowReportTests.cs` (4 tests, SQLite).

## Key source files
`Day11/piece1/scripts/`: `start-sql.ps1`, `start-api.ps1`, `seed.sql`, `seed.ps1`, `load-test.js` (k6),
`run-baseline.ps1`, `capture-plans.ps1`.

## Reproduce (Windows PowerShell, from the repository root)
```powershell
winget install GrafanaLabs.k6                       # once; open a new shell afterwards
.\Day11\piece1\scripts\start-sql.ps1                # container on port 14331, password only in a user env var
.\Day11\piece1\scripts\start-api.ps1                # terminal 1: creates QuotesProfiling via migrations
.\Day11\piece1\scripts\seed.ps1                     # terminal 2 (once the API listens on :5099)
# EF SQL for one request: restart the API with  start-api.ps1 -LogSql, call the endpoint twice, keep the 2nd request's lines
.\Day11\piece1\scripts\run-baseline.ps1             # restart API without -LogSql first; warm-up + 3 trials
.\Day11\piece1\scripts\capture-plans.ps1            # stop the API first; writes plans + statistics
dotnet test QuotesApi.slnx --configuration Release  # regression
```

## Baseline results (local, k6 v2.4.0, 4 VUs, 120 s, after warm-up, identical conditions)
| Trial | Requests | Throughput (req/s) | Errors | p50 | p99 | min / max |
|---|---|---|---|---|---|---|
| 1 | 44 | 0.355 | 0 % | 11.28 s | 11.75 s | 10.81 / 11.75 s |
| 2 | 44 | 0.355 | 0 % | 11.21 s | 11.87 s | 10.90 / 11.88 s |
| 3 | 44 | 0.347 | 0 % | 11.48 s | 12.10 s | 11.13 / 12.13 s |

All checks passed (status 200 and `authorCount == 100`: 88/88 per trial). Throughput is requests over the
whole run including the graceful-stop tail. A single unloaded request takes about 9.5 s. With only 44
samples per trial, p99 is effectively the slowest request. Raw data: `evidence/load/`. A first baseline attempt aborted at start-up because of an invalid k6 option (no
requests were measured); it was fixed and all three trials above were run fresh, so no failed run is included.
Caveat: API, SQL Server (Docker) and k6 share one laptop, so absolute numbers are machine-specific.

## Actual emitted SQL (`evidence/ef-sql-one-request.jsonl`, `evidence/ef-sql-summary.txt`)
One request = **101 database commands**:
```
   1 x SELECT [q0].[Author] FROM (SELECT DISTINCT [q].[Author] FROM [Quotes] AS [q] WHERE [q].[IsDeleted] = CAST(0 AS bit)) AS [q0] ORDER BY [q0].[Author]
 100 x SELECT [q].[Id], [q].[Author], [q].[IsDeleted], [q].[OwnerId], [q].[Text] FROM [Quotes] AS [q] WHERE [q].[IsDeleted] = CAST(0 AS bit) AND [q].[Author] = @author
```
`SlowReportTests` asserts the same shape (1 + one per author) on SQLite.

## Execution plans and statistics (`evidence/plans/*.sqlplan`, `evidence/sql-statistics.txt`)
Actual plans (contain run-time row counts), captured with `SET STATISTICS XML/IO/TIME ON`:
| Statement | Plan | Rows read → returned | Logical reads | CPU / elapsed |
|---|---|---|---|---|
| per-author query (x100) | Clustered Index Scan → Filter | 100,000 → 973 | 4,997 | 140 ms / 140 ms |
| authors query (x1) | Clustered Index Scan → Hash Match → Sort | scan of whole table → 100 | 4,997 | 283 ms / 282 ms |
| all 100 per-author queries | | | **499,700** | 9,972 ms / 10,441 ms |

## The two biggest problems (measured)
1. **N+1 round trips:** 101 commands per request, 100 of them the same statement. The 100 per-author
   queries cost about 10.4 s of SQL elapsed time of the ~9.5–11 s request.
2. **Missing index on `Quotes.Author`:** the only index is the clustered primary key. Each per-author query
   scans all 100,000 rows (4,997 pages) to return 973 (~1 %); 100 of them = 499,700 logical reads, about
   100x the table size. The same table is read 101 times, and with N+1 fixed alone it would still scan once.

Observation for the later fix: `Author` is `nvarchar(max)` in the migration, which SQL Server cannot use as
an index key. The fix needs a length-limited column first (`Quote.MaxAuthorLength` is already 200). SQL
Server's missing-index hint on the authors query (`IsDeleted`, 71 % estimated impact) does not cover the
per-author query.

## Verification
- Release build: 0 errors (10 warnings, existing NU1903 package advisory among them).
- Existing warning NU1903: `Microsoft.Bcl.Cryptography` 10.0.2 has a known high-severity advisory (GHSA-jhxf-6qff-p2jg). It predates this piece and is not changed here.
- Full suite (local): Unit 185, Domain 29, Integration 370, SqlServer 19 = **603 passed, 0 failed**.
  Integration's 370 includes the 4 new `SlowReportTests`; every other test is unchanged.

## Known limitations
- Results are local, single machine, not CI. p99 from 44 samples is coarse.
- Plans/statistics were captured by running the exact EF statements directly in SQL Server (parameter
  `nvarchar(4000)` like EF), warm buffer cache; not from the API process.
- The endpoint is anonymous like the other GETs; it exists only behind the profiling flag.
- The profiling SQL password lives in a user env var on this machine; nothing secret is committed.

## What I learned / what would break this
See `WHY.md`.
