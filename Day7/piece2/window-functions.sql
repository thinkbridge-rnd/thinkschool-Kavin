-- Day 7 Piece 2: window functions per author (SQL Server 2022).
-- Runs against the isolated exercise schema (dbo.Quotes with CreatedAt); see seed-test-data.sql.
-- Soft-deleted quotes are removed in the CTE, before any window function is evaluated.
-- ROW_NUMBER, SUM, LAG and LEAD order by CreatedAt ASC, Id ASC so identical timestamps are deterministic.
-- RANK intentionally orders by CreatedAt only, so quotes with the same timestamp share a rank.
WITH active AS (
    SELECT q.Id, q.Author, q.CreatedAt
    FROM dbo.Quotes AS q
    WHERE q.IsDeleted = 0
),
windowed AS (
    SELECT
        a.Author,
        a.Id,
        a.CreatedAt,
        ROW_NUMBER() OVER (PARTITION BY a.Author ORDER BY a.CreatedAt ASC, a.Id ASC) AS RowNum,
        -- No Id tie-breaker on purpose: identical CreatedAt values share a rank, then a gap follows.
        RANK()       OVER (PARTITION BY a.Author ORDER BY a.CreatedAt ASC)           AS RankByTime,
        SUM(1)       OVER (PARTITION BY a.Author ORDER BY a.CreatedAt ASC, a.Id ASC
                           ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)         AS RunningCount,
        LAG(a.CreatedAt)  OVER (PARTITION BY a.Author ORDER BY a.CreatedAt ASC, a.Id ASC) AS PreviousCreatedAt,
        LEAD(a.CreatedAt) OVER (PARTITION BY a.Author ORDER BY a.CreatedAt ASC, a.Id ASC) AS NextCreatedAt
    FROM active AS a
)
SELECT
    w.Author,
    w.Id,
    w.CreatedAt,
    w.RowNum,
    w.RankByTime,
    w.RunningCount,
    w.PreviousCreatedAt,
    -- Calendar days: counts midnight boundaries crossed. NULL for an author's first quote.
    DATEDIFF(DAY, w.PreviousCreatedAt, w.CreatedAt)                            AS DaysSincePrevious,
    -- Elapsed time for contrast, in hours. Seconds are the unit because DATEDIFF counts unit boundaries
    -- crossed (23:59:59 -> 00:00:00 is 1 minute and 1 day apart), not full elapsed units.
    CAST(DATEDIFF(SECOND, w.PreviousCreatedAt, w.CreatedAt) / 3600.0 AS decimal(10,2)) AS HoursSincePrevious,
    w.NextCreatedAt
FROM windowed AS w
ORDER BY w.Author ASC, w.RowNum ASC;
