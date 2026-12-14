# Day 7 Piece 2: Window Functions

## Objective
For each author, list every active quote with a running count and the number of days since the
author's previous quote, using `LAG()`. One statement, SQL Server 2022, with a non-recursive CTE.

## Isolated schema
The application's `dbo.Quotes` has no timestamp column. As in Piece 1, this exercise uses a throwaway
database `d7_piece2` whose `dbo.Quotes` adds `CreatedAt datetime2 NOT NULL`. Application code,
migrations and the real schema are unchanged, and Piece 1 files are untouched.

## Run
```bash
# password: read from your own environment, never commit it
docker cp seed-test-data.sql thinkschool-sql:/tmp/d7p2-seed.sql
docker cp window-functions.sql thinkschool-sql:/tmp/d7p2-q.sql
docker exec thinkschool-sql /opt/mssql-tools18/bin/sqlcmd -C -I -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -b -i /tmp/d7p2-seed.sql
docker exec thinkschool-sql /opt/mssql-tools18/bin/sqlcmd -C -I -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -b -d d7_piece2 -s "|" -W -i /tmp/d7p2-q.sql
```
The seed script drops and recreates only `d7_piece2`. Actual output and checks: `results.md`.

## The window functions
All use `PARTITION BY Author`, so every calculation restarts for each author.

| Function | What it does here |
|---|---|
| `ROW_NUMBER()` | 1, 2, 3... in `CreatedAt, Id` order. Always unique, so ties get different numbers. |
| `RANK()` | Ordered by `CreatedAt` only. Equal timestamps share a rank, then the next rank skips (1, 1, 3). |
| `SUM(1) OVER (... ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)` | Running count: the number of rows from the first one up to this row. The explicit `ROWS` frame matters: without it, `ORDER BY` defaults to `RANGE`, which treats tied rows as one group and gives them the same total. |
| `LAG(CreatedAt)` | The previous quote's timestamp in the same author's order. NULL on the first row. |
| `LEAD(CreatedAt)` | The next quote's timestamp. NULL on the last row. |

Soft-deleted rows are filtered in the CTE, so they never affect counts, previous or next values.

## Calendar days vs elapsed time
`DATEDIFF(DAY, a, b)` counts **midnight boundaries crossed**, not 24-hour periods.
- 23:59 to 00:01 is 2 minutes but **1 day**.
- 00:00 to 23:59:59 on the same date is almost 24 hours but **0 days**.

`DaysSincePrevious` uses calendar days (what "gap in days" usually means for dates). For real elapsed
time, use a smaller unit (`HoursSincePrevious` uses seconds / 3600). `DATEDIFF` counts boundaries for
every unit, so a coarse unit like minutes can still round up (23:59:59 to 00:00:00 is 1 minute).

## What I learned
- The frame clause decides what a "running" total means when ordering values tie.
- `RANK` shows ties; `ROW_NUMBER` hides them. Both are right for different questions.
- `DATEDIFF` is boundary arithmetic, not elapsed time. My first verification script assumed elapsed
  minutes and disagreed with SQL Server on 1 row; the database was right and my model was wrong.

## What would break this
- Filtering soft-deleted rows after the window functions, instead of before: counts and `LAG` would use deleted rows.
- Ordering by `CreatedAt` only inside the ordered windows: tied rows get arbitrary order for `LAG` and the running count.
- Dropping the explicit `ROWS` frame: tied timestamps would get equal running counts.
- A `NULL` or unreliable `CreatedAt` (imports, clock skew) gives wrong gaps.
- Author spelling or case variants (`Alice` vs `alice `) form different partitions (case follows collation).
- `DATEDIFF(DAY, ...)` with `datetimeoffset` values and mixed time zones would compare local times differently from UTC.
