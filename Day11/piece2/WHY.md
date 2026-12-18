# Day 11 — Piece 2: why it got faster, and what would break it

## Why it was slow (Piece 1) and what actually fixed it
1. **N+1 round trips.** 101 commands; 100 of them were the same statement, each loading full rows (including
   `Text`) just to count and sum them in C#. The database was asked to do the grouping 100 times in a loop.
   Fix: one `GROUP BY`, so SQL Server groups once and returns 100 small rows. This is the big win
   (101 commands -> 1, 499,700 logical reads -> 5,018, ~10 s -> ~0.15 s of SQL time).
2. **Scans.** Each of the 100 queries scanned all 100,000 rows. Once there is only one query, one scan is
   cheap; that is why the projection alone reached 45x and the index is only a secondary improvement.

## The index decision (measured, not assumed)
- `Author` was `nvarchar(max)`, which cannot be an index key. The domain already limits it to 200
  characters (`Quote.MaxAuthorLength`), so the column is now `nvarchar(200)`. The migration refuses to run if
  any row is longer, rather than truncating.
- The query needs `Author`, `IsDeleted`, `Id` and the length of `Text`. A filtered index on `Author` that only
  includes `Id` was **ignored by the optimizer**, since it would need a lookup into the table for `Text` for
  each row. Only `INCLUDE (Text)` makes it covering. Then the optimizer chose the index on its own, and a
  scan of it feeds a Stream Aggregate with no sort, because the index is already ordered by `Author`.
- A scan is the right operator: the report aggregates 97 % of the table, so a seek has nothing to skip.
- The filter `IsDeleted = 0` matches the global query filter, so the index holds only rows the report reads.
- Trade-off: the index duplicates `Text` (about 32 MB, 82 % of the table) and adds write cost. The gain
  is real but modest (SQL CPU 150 -> 104 ms; p50 205 -> 154 ms). I kept it because the assessment asks for
  the index and the evidence shows the optimizer uses it, but a reviewer could reasonably choose to drop it:
  that is the first thing I would challenge.

## Things that surprised me
- sqlcmd failed to create the filtered index until I used `-I` (QUOTED_IDENTIFIER). The first "index"
  experiments silently measured no index at all; I noticed because the plan still showed a clustered scan,
  and re-ran them.
- `LEN()` does not count trailing spaces. Moving the sum to SQL could have changed `totalTextLength` for old
  rows, so the query adds a sentinel character; a test with a trailing-space row proves it.
- p99 under load moved by 100+ ms between runs with identical code and schema, while p50 stayed within 3 ms.
  A tail percentile needs many samples and a quiet machine; the baseline's 44 samples make its p99 weak.

## What would break this
- A row with an `Author` longer than 200 characters before the migration (the migration stops safely).
- Big growth of `Text` or the table: the report is still O(rows) per request. At 100x the data it would
  need pre-aggregation, which I did not add (no caching was allowed or needed).
- Someone removing `IsDeleted = 0` from the global filter, or changing the report's columns: the index would
  stop covering the query and the optimizer would silently fall back to the clustered index (variant A).
- Changing the collation of `Author`: grouping and ordering follow the column collation, as before.
- Running the baseline worktree against a database migrated by this branch (the old code does not know the
  new migrations); the scripts keep `QuotesProfiling` (original schema) and `QuotesProfilingOptimized` separate.

## Interview questions
1. Why does `GroupBy` + `Select` run on the server here, and what would make EF Core evaluate it in memory?
2. Why was `nvarchar(max)` a problem for an index, and why not just add the index?
3. Why was the `(Author) INCLUDE (Id)` index ignored while `INCLUDE (Text)` was used?
4. Is an Index Scan bad here? When would you want a Seek?
5. Why does the migration check lengths before `ALTER COLUMN`, and why `LEN(x + N'x') - 1`?
6. Why is the mean of three p99 values not a pooled p99, and why is the baseline p99 weak?
7. How do you prove a query is one round trip (command-count test versus reading the plan)?
8. What is the cost of a covering filtered index, and how would you decide to keep it?
9. Why are SQLite and SQL Server tests both needed for this change?
