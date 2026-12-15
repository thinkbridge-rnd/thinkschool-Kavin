# Day 8 Piece 1 — Clustered vs Non-clustered Indexes

All numbers below are **local** measurements from SQL Server 2022 (16.0.4335.5, Developer, Linux container `thinkschool-sql`), database `d8_piece1`. They come from the last full run of `run-all.sh`; the raw files are in `evidence/`. Nothing was run on GitHub CI.

## Assessment objective

Show, with evidence, what a clustered index and two non-clustered indexes do to read cost on a 100,000-row `Quotes` table, what they cost on writes, and whether the optimizer really uses them (no index hints).

A separate, independent manual check by the author (different database and dataset) is documented in [`MANUAL_VERIFICATION.md`](MANUAL_VERIFICATION.md). The automated results in this README are unchanged by it.

## Implementation summary

1. `01` creates the database and `dbo.Quotes` as a **heap** (no primary key, no index).
2. `02` loads exactly **100,000** deterministic rows (every column is a pure function of `Id`; no `RAND`/`NEWID`/`GETDATE`). 80 authors, skewed: 95% of rows belong to 40 popular authors (top author 15,003 rows), 5% are spread over 40 occasional authors (102–155 rows each). `CreatedAt` grows over time (2016-01-13 → 2026-12-14, 837 rows in 2016 → 16,598 in 2026). Verified: `COUNT(*) = 100000`, 100000 distinct Ids, 80 distinct authors; the script throws if the count is not exactly 100,000.
3. `03` measures three queries on the heap (`SET STATISTICS IO, TIME, XML ON`).
4. For each step 1–3: `05` measures the query **immediately before**, `04` creates the one matching index, `05` measures **immediately after**.
5. `07` explains the key lookups and two cases where the optimizer ignores an index.
6. `06` measures write cost on two equivalent side tables (heap vs indexed). The main table is only read.

## Index DDL (exactly three)

```sql
CREATE UNIQUE CLUSTERED INDEX CIX_Quotes_Id ON dbo.Quotes (Id);
CREATE NONCLUSTERED INDEX IX_Quotes_Author ON dbo.Quotes (Author);
CREATE NONCLUSTERED INDEX IX_Quotes_CreatedAt ON dbo.Quotes (CreatedAt);
```

Size after creation (`evidence/step3-create-index.txt`, `evidence/09-index-shape.txt`): clustered = 3,657 leaf pages, depth 3 (3,682 used pages); `IX_Quotes_Author` = 488 leaf pages, depth 3 (511 used); `IX_Quotes_CreatedAt` = 205 leaf pages, depth 2 (219 used). The two non-clustered indexes add about 20% extra storage (730 pages on top of 3,682).

## Queries and the index each one uses

```sql
-- Q1 -> CIX_Quotes_Id
SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM dbo.Quotes WHERE Id BETWEEN 50000 AND 50049;
-- Q2 -> IX_Quotes_Author
SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM dbo.Quotes WHERE Author = N'Richard Feynman';
-- Q3 -> IX_Quotes_CreatedAt
SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM dbo.Quotes WHERE CreatedAt >= '2024-03-01' AND CreatedAt < '2024-03-04';
```

Rows returned: Q1 = 50, Q2 = 102, Q3 = 111 (0.05%–0.11% of the table).

## Logical reads before and after

"Before" is measured immediately before that query's index is created (so Q2 and Q3 "before" already have the clustered index; the heap baseline is shown separately).

| Query | Heap baseline | Immediately before | After index | Reduction vs immediately-before | Reduction vs heap |
|---|---|---|---|---|---|
| Q1 Id range (`CIX_Quotes_Id`) | 3,651 | 3,651 (heap) | **6** | **99.8%** | 99.8% |
| Q2 Author (`IX_Quotes_Author`) | 3,651 | 3,670 (clustered scan) | **325** | **91.1%** | 91.1% |
| Q3 CreatedAt (`IX_Quotes_CreatedAt`) | 3,651 | 3,670 (clustered scan) | **350** | **90.5%** | 90.4% |

CPU/elapsed time (warm cache, one run each, so only indicative): Q1 9/10 ms → 0/0 ms; Q2 12/11 ms → 0/1 ms; Q3 11/9 ms → 3/1 ms. Logical reads are the reliable number; milliseconds this small are noise. Source: `evidence/03-baseline-measurements.txt`, `evidence/step{1,2,3}-{before,after}.txt`. Page counts can differ by 1–3 pages when the indexes are rebuilt (for example Q1 after was 5 or 6 and the clustered scan 3,670–3,672 across four full runs I made; only the last run's files are kept).

**Results identical:** each query returns the same row count and the same order-independent checksum (`COUNT_BIG`, `CHECKSUM_AGG(CHECKSUM(all columns))`, `SUM(Id)`) at baseline, before and after (`evidence/result-fingerprints.txt`): Q1 = 50 rows, Q2 = 102, Q3 = 111, checksums unchanged at every stage.

## Actual execution plan observations

Plans are real actual plans (`SET STATISTICS XML ON`) saved in `evidence/plans/*.sqlplan` (open in SSMS/Azure Data Studio). Operator list: `evidence/plan-summary.txt`. No index hints are used in any script.

| Plan | Operators |
|---|---|
| Q1/Q2/Q3 heap | `Table Scan` (reads all 3,651 pages for 50/102/111 rows) |
| Q1 after | `Clustered Index Seek` on `CIX_Quotes_Id` |
| Q2/Q3 before | `Clustered Index Scan` (the clustered index *is* the table, so a scan is still a full read: 3,670 pages) |
| Q2 after | `Index Seek` on `IX_Quotes_Author` → `Nested Loops` → `Clustered Index Seek` (**Key Lookup**, 102 executions) |
| Q3 after | `Index Seek` on `IX_Quotes_CreatedAt` → `Nested Loops` → `Clustered Index Seek` (**Key Lookup**, 111 executions), with a `Merge Interval` / `Constant Scan` / `Compute Scalar` branch in front |

**Why the Key Lookups are expected.** The non-clustered index holds only `Author` (or `CreatedAt`) plus the clustered key `Id`. The queries ask for `Text`, `Category`, `IsDeleted` as well, so for every matching row SQL Server walks the clustered index again (depth 3 = 3 reads per lookup). Index depth is 3, so a lookup costs at most about 3 reads; the plan counters for Q2 show 4 reads for the Author seek and 276 for 102 lookups. It is still 91% cheaper than scanning, because the lookup count is small.

**Proof that the lookup is the cost (`07-diagnostics.sql`, no hints):**

| Diagnostic | Result |
|---|---|
| D1 `SELECT Id, Author ... WHERE Author = 'Richard Feynman'` (covered by the index) | `Index Seek` only, no lookup, **4** reads (vs 325 with all columns) |
| D2 `Author = 'Oscar Wilde'` (15,003 rows, 15%) | `Clustered Index Scan`, 3,670 reads. The optimizer decided 15,003 lookups would cost more than one scan, so it ignores `IX_Quotes_Author`. |
| D3 `CreatedAt` for all of 2025 (15,834 rows) | `Clustered Index Scan`, 3,670 reads. Same reason. |

So a non-clustered index only helps when the query is selective enough, or covers the columns it needs.

**The Merge Interval branch in Q3 (checked in `08-read-gap-and-typed-dates-check.sql`).** The plan shows `GetRangeWithMismatchedTypes('2024-03-01...')` because the date literals are strings compared with a `DATETIME2(0)` column. Using `CAST(... AS DATETIME2(0))` literals or `DATETIME2(0)` parameters (`sp_executesql`) gives a simpler plan (`Nested Loops` → `Index Seek` + Key Lookup, with no `Merge Interval`/`Constant Scan`/`Compute Scalar`), but the logical reads are identical (350) and the rows are the same. So there is no read benefit, and I kept the Q3 text unchanged so that all measurements use one query. Typed parameters (as EF Core sends) would get the simpler plan.

**The 45-read gap (explained, not fully proven).** For Q2 and Q3 the `STATISTICS IO` total (325 and 350) is 45 higher than the sum of the per-operator `ActualLogicalReads` in the saved plan (4+276 and 2+303); `08-read-gap-and-typed-dates-check.sql` reproduces this with documented features only. Both plans show `WithUnorderedPrefetch="1"` on the Nested Loops join, and the gap appears only in plans with Key Lookups (the covered query D1 has 4 reads in both counters). My conclusion is that the extra reads come from nested-loop prefetch, which `STATISTICS IO` counts but the per-operator counters do not attribute. During development I confirmed this once, interactively, by disabling prefetch for the query with an undocumented trace flag: the totals dropped to 310 and 335 and matched the operator sums exactly. That check is deliberately **not** part of the shipped scripts or evidence, so treat the prefetch explanation as a well-supported hypothesis rather than documented behaviour. It does not change any conclusion: the benchmark uses the `STATISTICS IO` totals under default behaviour.

## Observed write-side cost

`06-write-performance.sql`: two identical side tables of 100,000 rows (heap vs the same three indexes), same workload from one staging table (Ids 100,001+), 1 warm-up run discarded, 7 recorded runs, heap/indexed order alternating, one connection, no concurrent writers. Each run is rolled back so every repetition starts from the same state, which means **the commit/log-flush time is not included** in the timings; log bytes written (measured before the rollback) are reported separately. Main table checksum before = after (`1594812768`, 100,000 rows); both side tables returned to 100,000 rows.

| Workload | Heap median (min–max) | Indexed median (min–max) | Extra | Time overhead | Log bytes (heap → indexed) |
|---|---|---|---|---|---|
| One `INSERT…SELECT` of 10,000 rows | 32.8 ms (28.6–242.8) | 139.4 ms (135.3–156.3) | +106.6 ms | **+325%** | 3,776,264 → 6,046,412 (+60.1%) |
| 2,000 single-row `INSERT`s | 20.5 ms (20.5–20.5) | 32.8 ms (28.7–646.8) | +12.3 ms | **+60%** | 762,248 → 1,287,036 (+68.8%) |

That is about 11 µs extra per row in the batch and 6 µs per row in the loop. Timings are noisy on this shared server (within this one run the heap batch ranged from 28.6 to 242.8 ms and the indexed row-by-row loop from 28.7 to 646.8 ms, single outliers that the median ignores), so treat the time percentages as an order of magnitude (roughly 1.6x to 4.3x slower); the **log-byte figures are deterministic and are the firmer evidence**. Source: `evidence/06-write-performance.txt` (raw per-run values included).

## What did I learn?

- A heap has no order, so any query must read every page (3,651 reads for 50, 102 or 111 rows).
- The clustered index *is* the table, sorted by `Id`. Id lookups need about 3 levels of pages plus the leaf pages that hold the rows (6 reads in total for 50 rows).
- A non-clustered index is a separate sorted copy of one column plus the clustered key. It is great for selective filters, but every extra column in the `SELECT` costs one Key Lookup per row.
- The optimizer decides by estimated cost: with about 100 rows it uses the index; with about 15,000 rows it scans. I never had to force it.
- Indexes are not free: in this test the same inserts took roughly 1.6x to 4.3x longer, wrote 60–69% more log, and the two extra indexes use about 20% more storage.
- Do not trust milliseconds at this size; logical reads were stable to within 1–3 pages between full runs.

## What would break this?

- Larger or more even data: if an author had 5–15% of the rows, `IX_Quotes_Author` would be ignored (see D2/D3).
- Stale statistics or very different data distribution: the optimizer could choose a scan or a bad estimate.
- Adding columns to the `SELECT` list is what makes the Key Lookup expensive; selecting only indexed columns removes it (D1). An `INCLUDE` column index is the usual fix, and was out of scope here ("exactly three indexes").
- A random clustered key (a GUID) generally causes page splits on insert; an ever-increasing `Id` avoids that. This was not measured here.
- Other providers (SQLite, PostgreSQL) have different planners and different clustering rules; this is SQL Server 2022 only.
- A busy shared server: timings in `06` would be noisier. The test is also not a durable-commit benchmark (rollback, see above).

## Known limitations

- One server, warm cache, no buffer-cache clearing (the shared server was not touched). Elapsed-time numbers are small and only indicative.
- The write test excludes commit/log-flush time (rollback), uses side tables built by `INSERT…SELECT` (not the main table), one connection, no concurrent writers or lock contention, and two modest workloads. Time-overhead percentages vary between runs; log bytes do not.
- The prefetch explanation of the 45-read gap is a hypothesis (see above); the confirming check used an undocumented trace flag and is not part of the shipped workflow.
- Q3 uses string date literals (see above); typed parameters would give a simpler plan with the same reads.
- Rows average about 288 bytes, so the table is about 3,650 pages (about 29 MB); a larger table would likely make the ratios larger (not measured).

## Reproduction instructions

Requirements: Docker Desktop running, and the existing SQL Server 2022 container named `thinkschool-sql` started (`docker start thinkschool-sql`). The `sa` password is read *inside the container* from `MSSQL_SA_PASSWORD`; it is never typed, printed or committed. Only objects inside `d8_piece1` are created/dropped.

```bash
cd Day8/piece1
MSYS_NO_PATHCONV=1 ./run-all.sh        # Git Bash/WSL; rebuilds everything and rewrites evidence/ in about 30 seconds
```

Or run a single script (same pattern as Day 7):

```bash
docker exec -i thinkschool-sql bash -c '/opt/mssql-tools18/bin/sqlcmd -C -I -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -y 0 -b -i /dev/stdin' < 01-create-table.sql
docker exec -i thinkschool-sql bash -c '/opt/mssql-tools18/bin/sqlcmd -C -I -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -d d8_piece1 -y 0 -b -v Step=1 -i /dev/stdin' < 05-indexed-measurements.sql
```

Order: `01` → `02` → `03` → (`05` Step=1, `04` Step=1, `05` Step=1) → same for Step 2 and 3 → `07` → `08` → `09` → `06`. Plans are written to `evidence/plans/`, statistics to `evidence/*.txt`. The statistics files keep only the section markers, index state, fingerprints, the `Table 'Quotes'…` I/O line and the CPU/elapsed line of each measured query (result rows and unrelated messages are dropped by `run-all.sh`).

## Files

| File | Purpose |
|---|---|
| `01-create-table.sql` | Database + heap table |
| `02-generate-data.sql` | 100,000 deterministic rows + verification |
| `03-baseline-measurements.sql` | Heap baseline, statistics + actual plans |
| `04-create-indexes.sql` | One index per run (`-v Step=1/2/3`) |
| `05-indexed-measurements.sql` | One query per run (`-v Step=1/2/3`), before and after each index |
| `06-write-performance.sql` | Heap vs indexed insert cost |
| `07-diagnostics.sql` | Key-lookup and scan explanations |
| `08-read-gap-and-typed-dates-check.sql` | Read-gap evidence and typed-date plan check (documented features only) |
| `MANUAL_VERIFICATION.md` | Author's independent manual run (separate dataset) |
| `09-index-shape.sql` | Index depth and size |
| `run-all.sh` | Runs everything and saves evidence |
| `evidence/` | Statistics output, 16 actual plans (`plans/*.sqlplan`), `plan-summary.txt`, `result-fingerprints.txt` |
