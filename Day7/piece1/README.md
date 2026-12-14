# Day 7 Piece 1 — Joins and CTEs

## Objective
One T-SQL statement: top 10 authors by active quote count with their most recent quote.
Non-recursive CTE, `COUNT(*) OVER (PARTITION BY Author)`, and
`ROW_NUMBER() OVER (PARTITION BY Author ORDER BY CreatedAt DESC, Id DESC)`.
No joins (all data is in one table), no correlated subqueries.

## Isolated schema difference
The application's `dbo.Quotes` (EF migration `InitialSqlServer`) has no timestamp column.
The assessment allows a fresh database, so this exercise uses a throwaway `d7_quotes`
database whose `dbo.Quotes` **adds `CreatedAt datetime2 NOT NULL`** (and uses bounded
`nvarchar` lengths matching the domain limits). The application code, migrations and real
schema are unchanged; this query does **not** run against the application database as-is.

## Run
```bash
docker run -d --name d7-sql -e ACCEPT_EULA=Y -e "MSSQL_SA_PASSWORD=<local password>" -p 14331:1433 <image pinned in Quotes.Tests.SqlServer>
docker cp seed-test-data.sql d7-sql:/seed.sql ; docker cp author-quote-report.sql d7-sql:/q.sql
docker exec d7-sql /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P <pw> -i /seed.sql
docker exec d7-sql /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P <pw> -d d7_quotes -i /q.sql
docker rm -f d7-sql
```
Output and checks: `results.md`.

## Why a CTE, not a correlated subquery
A CTE lets the window results be filtered (`rn = 1`) in one readable statement, without a per-author subquery.

## Concepts
- **INNER JOIN** keeps matching rows only; **LEFT JOIN** keeps all left rows with NULLs when nothing matches. Not needed here: one table.
- **CTE**: a named, statement-scoped result set. A non-recursive CTE is mostly a readability tool; SQL Server may expand it like a view, so it is not a guarantee of one scan or better speed.
- **Window function**: computes over a partition without collapsing rows (unlike GROUP BY). Filtering on one needs a CTE/subquery because `WHERE` runs before windows.

## Performance
Not measured (37 rows). Plan shape depends on the optimizer and data; compare actual execution plans before claiming a benefit. A candidate index is `(IsDeleted, Author, CreatedAt DESC, Id DESC)` to support the partition sort; unverified.

## What I learned
- A window function keeps detail rows next to aggregates; `rn = 1` needs a CTE.
- The highest Id is not always the newest row (backfills), so recency needs its own column.
- A deterministic order needs a unique final tie-breaker (`Id`), at both levels: latest quote and top 10.

## What would break this
- Dropping `Id DESC`: rows with equal `CreatedAt` make the latest quote non-deterministic (Bob).
- Dropping `IsDeleted = 0`: deleted quotes inflate counts or appear as latest (Alice, Mallory).
- Dropping `Author ASC`: the top-10 cut among equal counts becomes arbitrary.
- Author spelling or whitespace variants count as different authors (case follows collation).
- Unreliable `CreatedAt` (clock skew, imports) gives wrong "latest".
- `TOP` is T-SQL; SQLite needs `LIMIT`.
