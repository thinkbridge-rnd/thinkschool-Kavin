-- Deterministic profiling data: 100 authors x 1,000 quotes = 100,000 rows.
-- Every 37th quote is soft-deleted (37 is coprime with 100, so every author keeps some):
-- 2,702 deleted, 97,298 visible, 972 to 973 visible per author.
-- Run against the QuotesProfiling database only (guard below). Refuses to run on a
-- non-empty table, so it never overwrites data.
SET NOCOUNT ON;
IF DB_NAME() <> N'QuotesProfiling' THROW 50001, 'Wrong database: expected QuotesProfiling.', 1;
IF EXISTS (SELECT 1 FROM dbo.Quotes) THROW 50002, 'dbo.Quotes is not empty; drop the database to re-seed.', 1;

;WITH n AS (
    SELECT TOP (100000) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i
    FROM sys.all_columns a CROSS JOIN sys.all_columns b
)
INSERT INTO dbo.Quotes (Author, [Text], IsDeleted, OwnerId)
SELECT
    CONCAT(N'Author ', RIGHT(CONCAT(N'000', ((i - 1) % 100) + 1), 3)),
    CONCAT(N'Quote #', i, N' - ', REPLICATE(N'the quick brown fox jumps over the lazy dog ', 3)),
    CASE WHEN i % 37 = 0 THEN 1 ELSE 0 END,
    N'internal:profiling'
FROM n
ORDER BY i;

SELECT COUNT(*) AS TotalQuotes,
       COUNT(DISTINCT Author) AS Authors,
       SUM(CASE WHEN IsDeleted = 1 THEN 1 ELSE 0 END) AS Deleted
FROM dbo.Quotes;
