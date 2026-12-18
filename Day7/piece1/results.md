# Results — author-quote-report.sql

**Local run, not CI.** SQL Server 2022 (RTM-CU27-GDR) in a throwaway Docker container
(image pinned in `Quotes.Tests.SqlServer`), database `d7_quotes`, seeded by
`seed-test-data.sql` (13 authors, 37 rows, isolated schema with `CreatedAt`).
No production or application data touched.

## Actual output (sqlcmd, copied unedited)

```
Author|QuoteCount|LatestQuoteId|LatestCreatedAt|LatestQuoteText
------|----------|-------------|---------------|---------------
Alice|6|33|2026-01-01 00:40:00.0000000|A5-latest-active
Bob|6|36|2026-01-01 00:41:00.0000000|B6-tie-b-wins-by-Id
Carol|4|31|2026-01-01 00:31:00.0000000|C4
Dave|4|32|2026-01-01 00:32:00.0000000|D4
Erin|3|27|2026-01-01 00:27:00.0000000|E3
Frank|3|28|2026-01-01 00:28:00.0000000|F3
Grace|2|21|2026-01-01 00:21:00.0000000|G2
Heidi|2|22|2026-01-01 00:22:00.0000000|H2
Ivan|1|9|2026-01-01 00:09:00.0000000|I1
Judy|1|10|2026-01-01 00:10:00.0000000|J1

(10 rows affected)
```

## Independent cross-check (GROUP BY + MAX(CreatedAt); correlated subqueries used only for verification)

```
Author|Active|MaxTs|RowsAtMaxTs|ExpectedId|Deleted
Alice|6|2026-01-01 00:40:00.0000000|1|33|1
Bob|6|2026-01-01 00:41:00.0000000|2|36|0
Carol|4|2026-01-01 00:31:00.0000000|1|31|0
Dave|4|2026-01-01 00:32:00.0000000|1|32|0
Erin|3|2026-01-01 00:27:00.0000000|1|27|0
Frank|3|2026-01-01 00:28:00.0000000|1|28|0
Grace|2|2026-01-01 00:21:00.0000000|1|21|0
Heidi|2|2026-01-01 00:22:00.0000000|1|22|0
Ivan|1|2026-01-01 00:09:00.0000000|1|9|0
Judy|1|2026-01-01 00:10:00.0000000|1|10|0
Karl|1|2026-01-01 00:11:00.0000000|1|11|0
Liam|1|2026-01-01 00:12:00.0000000|1|12|0
Mallory|0|NULL|0|NULL|2
```

## Findings

| Check | Evidence |
|---|---|
| Counts | Report `QuoteCount` equals independent `Active` for all 10 rows. |
| Chronology vs Id | Alice: highest active Id is 37 (backfilled, 00:00), but latest by `CreatedAt` is Id 33 (00:40). Report returns 33. |
| Timestamp tie | Bob: Ids 34 and 36 both 00:41 (`RowsAtMaxTs = 2`); `Id DESC` picks 36. |
| Soft delete | Alice's newest row (Id 35, 00:50) is deleted: excluded from count (6, not 7) and from latest. |
| All-deleted author | Mallory (0 active) absent. |
| Count tie | Alice = Bob = 6; Carol = Dave = 4 etc. ordered by `Author ASC`. |
| TOP 10 | 12 eligible authors; Karl and Liam (1 each, after Ivan, Judy by name) cut. |
