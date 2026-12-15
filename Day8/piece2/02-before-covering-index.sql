-- Day 8 Piece 2 - Step 2: BEFORE the covering index (only CIX_Quotes_Id and IX_Quotes_Author exist).
-- 1) one execution with the ACTUAL plan (STATISTICS XML) for evidence/before.sqlplan
-- 2) seven further, identical executions with STATISTICS IO + TIME (warm cache, same session)
-- 3) a high-resolution timing section (STATISTICS TIME only has 1 ms resolution)
-- 4) the result rows are saved to dbo.ResultBefore (separate statement, not measured) for 05-verify-results.sql
-- No index hints, no trace flags: the optimizer chooses freely.
SET NOCOUNT ON;
USE d8_piece2;
GO
PRINT '=== Index state ===';
SELECT i.index_id, i.type_desc, i.name FROM sys.indexes AS i WHERE i.object_id = OBJECT_ID(N'dbo.Quotes') ORDER BY i.index_id;
GO
PRINT '=== PLAN RUN (actual execution plan) ===';
SET STATISTICS IO ON; SET STATISTICS TIME ON; SET STATISTICS XML ON;
GO
SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted
FROM dbo.Quotes
WHERE Author = N'Richard Feynman';
GO
SET STATISTICS XML OFF;
GO
PRINT '=== MEASURED RUN ===';
GO
SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted
FROM dbo.Quotes
WHERE Author = N'Richard Feynman';
GO 7
SET STATISTICS TIME OFF; SET STATISTICS IO OFF;
GO
PRINT '=== TIMING (7 rounds x 200 executions; columns assigned to variables so no rows travel to the client) ===';
GO
DECLARE @round INT = 1, @i INT, @t0 DATETIME2(7);
DECLARE @id INT, @a NVARCHAR(100), @tx NVARCHAR(500), @cat NVARCHAR(50), @cr DATETIME2(0), @del BIT;
DECLARE @r TABLE (Round INT NOT NULL, MicrosPerExecution DECIMAL(12,2) NOT NULL);
WHILE @round <= 7
BEGIN
    SET @i = 0;
    SET @t0 = SYSDATETIME();
    WHILE @i < 200
    BEGIN
        SELECT @id = Id, @a = Author, @tx = [Text], @cat = Category, @cr = CreatedAt, @del = IsDeleted
        FROM dbo.Quotes
        WHERE Author = N'Richard Feynman';
        SET @i += 1;
    END;
    INSERT @r (Round, MicrosPerExecution) VALUES (@round, DATEDIFF_BIG(MICROSECOND, @t0, SYSDATETIME()) / 200.0);
    SET @round += 1;
END;
SELECT Round, MicrosPerExecution FROM @r ORDER BY Round;
SELECT DISTINCT 'MedianMicrosPerExecution' AS Label, PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY MicrosPerExecution) OVER () AS MedianMicros FROM @r;
GO
DROP TABLE IF EXISTS dbo.ResultBefore;
SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted
INTO dbo.ResultBefore
FROM dbo.Quotes
WHERE Author = N'Richard Feynman';
GO
PRINT '=== Saved rows ===';
SELECT COUNT_BIG(*) AS RowsSaved FROM dbo.ResultBefore;
GO
