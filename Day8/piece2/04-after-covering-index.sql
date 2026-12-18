-- Day 8 Piece 2 - Step 4: AFTER the covering index. The query text is identical to 02-before-covering-index.sql.
-- IX_Quotes_Author (the original index) still exists, so the optimizer has to choose between the
-- two non-clustered indexes on its own. No hints, no trace flags.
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
DROP TABLE IF EXISTS dbo.ResultAfter;
SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted
INTO dbo.ResultAfter
FROM dbo.Quotes
WHERE Author = N'Richard Feynman';
GO
PRINT '=== Saved rows ===';
SELECT COUNT_BIG(*) AS RowsSaved FROM dbo.ResultAfter;
GO
