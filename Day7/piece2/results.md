# Results: window-functions.sql

**Local run, not CI.** Microsoft SQL Server 2022 (RTM-CU28-GDR) (KB5 in the existing `thinkschool-sql` Docker container,
isolated database `d7_piece2` (created by `seed-test-data.sql`; no other database was touched).
23 seeded rows, 4 of them soft-deleted, 19 active rows across 7 authors.

## Actual output (sqlcmd, copied unedited)

```
Author|Id|CreatedAt|RowNum|RankByTime|RunningCount|PreviousCreatedAt|DaysSincePrevious|HoursSincePrevious|NextCreatedAt
------|--|---------|------|----------|------------|-----------------|-----------------|------------------|-------------
Alice|1|2026-01-01 09:00:00.0000000|1|1|1|NULL|NULL|NULL|2026-01-01 17:30:00.0000000
Alice|2|2026-01-01 17:30:00.0000000|2|2|2|2026-01-01 09:00:00.0000000|0|8.50|2026-01-03 00:10:00.0000000
Alice|3|2026-01-03 00:10:00.0000000|3|3|3|2026-01-01 17:30:00.0000000|2|30.67|2026-01-03 00:10:00.0000000
Alice|4|2026-01-03 00:10:00.0000000|4|3|4|2026-01-03 00:10:00.0000000|0|.00|2026-01-10 08:00:00.0000000
Alice|6|2026-01-10 08:00:00.0000000|5|5|5|2026-01-03 00:10:00.0000000|7|175.83|NULL
Bob|7|2026-02-01 23:59:00.0000000|1|1|1|NULL|NULL|NULL|2026-02-02 00:01:00.0000000
Bob|8|2026-02-02 00:01:00.0000000|2|2|2|2026-02-01 23:59:00.0000000|1|.03|2026-02-02 12:00:00.0000000
Bob|9|2026-02-02 12:00:00.0000000|3|3|3|2026-02-02 00:01:00.0000000|0|11.98|2026-03-01 10:00:00.0000000
Bob|10|2026-03-01 10:00:00.0000000|4|4|4|2026-02-02 12:00:00.0000000|27|646.00|NULL
Carol|11|2026-01-15 10:00:00.0000000|1|1|1|NULL|NULL|NULL|NULL
Dave|13|2026-01-22 10:00:00.0000000|1|1|1|NULL|NULL|NULL|NULL
Frank|17|2026-04-01 09:00:00.0000000|1|1|1|NULL|NULL|NULL|2026-04-01 09:00:00.0000000
Frank|18|2026-04-01 09:00:00.0000000|2|1|2|2026-04-01 09:00:00.0000000|0|.00|2026-04-10 09:00:00.0000000
Frank|16|2026-04-10 09:00:00.0000000|3|3|3|2026-04-01 09:00:00.0000000|9|216.00|NULL
Grace|19|2026-05-01 00:00:00.0000000|1|1|1|NULL|NULL|NULL|2026-05-01 23:59:59.0000000
Grace|20|2026-05-01 23:59:59.0000000|2|2|2|2026-05-01 00:00:00.0000000|0|24.00|2026-05-02 00:00:00.0000000
Grace|21|2026-05-02 00:00:00.0000000|3|3|3|2026-05-01 23:59:59.0000000|1|.00|NULL
Heidi|22|2025-12-31 23:00:00.0000000|1|1|1|NULL|NULL|NULL|2026-01-01 01:00:00.0000000
Heidi|23|2026-01-01 01:00:00.0000000|2|2|2|2025-12-31 23:00:00.0000000|1|2.00|NULL

(19 rows affected)
```

## Independent verification

A separate Python script read the raw table (`Id, Author, IsDeleted, CreatedAt`, including deleted
rows) and recomputed every column from scratch: it dropped deleted rows, sorted by `(CreatedAt, Id)`,
and computed row number, rank (1 + rows strictly earlier), running count, calendar-day gap and elapsed
hours. **19 of 19 rows matched, 0 mismatches.**

| Check | Evidence |
|---|---|
| Running count | Equals the row number within each author and restarts at 1 for every author. |
| Partition reset | The first row of each author has `PreviousCreatedAt`, `DaysSincePrevious` and `HoursSincePrevious` = NULL (Alice 1, Bob 7, Carol 11, Dave 13, Frank 17, Grace 19, Heidi 22). |
| Soft delete | Alice's deleted Id 5 (2026-01-05) is absent. Alice's Id 6 compares against Id 4: 7 days, not 5. Dave's only active quote (Id 13) has a NULL gap even though a deleted quote precedes it. Erin (all deleted) does not appear. |
| Ties | Alice Id 3 and 4 (identical timestamp): `RankByTime` is 3 and 3, the next quote is rank 5; `RowNum` stays 3, 4. The same for Frank Id 17 and 18 (ranks 1, 1, then 3). |
| Order by time, not Id | Frank Id 16 has the lowest Id of the three but the latest date, so it is the third row. |
| Calendar days vs elapsed | Bob Id 8: 2 minutes (0.03 h) after Id 7 but `DaysSincePrevious` = 1 (crossed midnight). Grace Id 20: 23:59:59 after Id 19, shown as 24.00 h because the hours are rounded to 2 decimals, but 0 calendar days. Grace Id 21: 1 second after Id 20 but 1 day. Heidi Id 23: 2.00 h later across a year boundary = 1 day. |
| Same-day quotes | Alice Id 2 and Bob Id 9: `DaysSincePrevious` = 0. |
| LEAD | `NextCreatedAt` equals the next row's `CreatedAt`, and is NULL on each author's last row. |
