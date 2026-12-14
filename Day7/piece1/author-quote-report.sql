-- Day 7 Piece 1: top 10 authors by active quote count, with their most recent quote.
-- Target: SQL Server (T-SQL). Runs against the isolated exercise schema, whose dbo.Quotes
-- adds CreatedAt datetime2 to the application columns (see README / seed-test-data.sql).
WITH ranked AS (
    SELECT
        q.Author,
        q.Id,
        q.[Text],
        q.CreatedAt,
        COUNT(*)     OVER (PARTITION BY q.Author)                                   AS QuoteCount,
        ROW_NUMBER() OVER (PARTITION BY q.Author ORDER BY q.CreatedAt DESC, q.Id DESC) AS rn
    FROM dbo.Quotes AS q
    WHERE q.IsDeleted = 0
)
SELECT TOP (10)
    r.Author,
    r.QuoteCount,
    r.Id        AS LatestQuoteId,
    r.CreatedAt AS LatestCreatedAt,
    r.[Text]    AS LatestQuoteText
FROM ranked AS r
WHERE r.rn = 1
ORDER BY r.QuoteCount DESC, r.Author ASC;
