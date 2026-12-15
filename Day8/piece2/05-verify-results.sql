-- Day 8 Piece 2 - Step 5: prove the query returns exactly the same rows before and after the covering index.
-- Exact comparison: row counts, then EXCEPT in both directions on every column. Any difference fails the script.
SET NOCOUNT ON;
USE d8_piece2;
GO
DECLARE @before BIGINT = (SELECT COUNT_BIG(*) FROM dbo.ResultBefore);
DECLARE @after  BIGINT = (SELECT COUNT_BIG(*) FROM dbo.ResultAfter);
DECLARE @onlyBefore BIGINT = (SELECT COUNT_BIG(*) FROM (SELECT * FROM dbo.ResultBefore EXCEPT SELECT * FROM dbo.ResultAfter) AS d);
DECLARE @onlyAfter  BIGINT = (SELECT COUNT_BIG(*) FROM (SELECT * FROM dbo.ResultAfter EXCEPT SELECT * FROM dbo.ResultBefore) AS d);
SELECT @before AS RowsBefore, @after AS RowsAfter, @onlyBefore AS RowsOnlyInBefore, @onlyAfter AS RowsOnlyInAfter,
       CASE WHEN @before = @after AND @onlyBefore = 0 AND @onlyAfter = 0 AND @before > 0 THEN 'IDENTICAL' ELSE 'DIFFERENT' END AS Verdict;
IF NOT (@before = @after AND @onlyBefore = 0 AND @onlyAfter = 0 AND @before > 0)
    THROW 50030, 'Result sets before and after the covering index are not identical.', 1;
GO
-- Fingerprint of the saved rows (order independent), shown for the evidence file.
SELECT 'before' AS Stage, COUNT_BIG(*) AS Rows_, CHECKSUM_AGG(CHECKSUM(Id, Author, [Text], Category, CreatedAt, IsDeleted)) AS Chk, SUM(CAST(Id AS BIGINT)) AS SumId FROM dbo.ResultBefore
UNION ALL
SELECT 'after', COUNT_BIG(*), CHECKSUM_AGG(CHECKSUM(Id, Author, [Text], Category, CreatedAt, IsDeleted)), SUM(CAST(Id AS BIGINT)) FROM dbo.ResultAfter;
GO
-- Storage trade-off: the covering index copies four extra columns into every leaf row.
SELECT i.name, i.type_desc, ps.used_page_count AS used_pages, CAST(ps.used_page_count * 8.0 / 1024 AS DECIMAL(9,2)) AS used_mb
FROM sys.indexes AS i
JOIN sys.dm_db_partition_stats AS ps ON ps.object_id = i.object_id AND ps.index_id = i.index_id
WHERE i.object_id = OBJECT_ID(N'dbo.Quotes')
ORDER BY i.index_id;
GO
-- Is Id present in the covering index leaf? (index_column_id list: key = Author, included = 4 columns; Id is the row locator)
SELECT i.name, ic.key_ordinal, ic.is_included_column, c.name AS column_name
FROM sys.indexes AS i
JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
WHERE i.object_id = OBJECT_ID(N'dbo.Quotes') AND i.name = N'IX_Quotes_Author_Covering'
ORDER BY ic.is_included_column, ic.key_ordinal, c.name;
GO
