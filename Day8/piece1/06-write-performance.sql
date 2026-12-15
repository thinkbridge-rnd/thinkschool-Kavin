-- Day 8 Piece 1 - Step 6: write-side cost of the indexes.
-- Two EQUIVALENT side tables are built from dbo.Quotes (the main dataset is only read, never changed):
--   dbo.QuotesWriteHeap     : same 100,000 rows, no index
--   dbo.QuotesWriteIndexed  : same 100,000 rows, the same three indexes as dbo.Quotes
-- Identical workloads are then inserted into both (rows come from the same #Workload staging table):
--   batch    : one INSERT ... SELECT of 10,000 rows
--   rowbyrow : 2,000 single-row INSERT statements in a loop
-- Every run happens inside a transaction that is ROLLED BACK, so both tables are in exactly the same
-- state for every repetition. The commit (log flush to disk) is therefore NOT part of the timing;
-- the log bytes written are recorded separately. Run 0 is a warm-up and is discarded.
-- Heap/indexed order alternates every run so neither side always benefits from a warm cache.
SET NOCOUNT ON;
USE d8_piece1;
GO
IF OBJECT_ID(N'dbo.Quotes') IS NULL THROW 50020, 'Run 01 and 02 first.', 1;
DECLARE @n INT = (SELECT COUNT(*) FROM dbo.Quotes);
IF @n <> 100000 THROW 50021, 'dbo.Quotes must hold exactly 100000 rows.', 1;
GO
-- Fingerprint of the MAIN table before the test, to prove it is unchanged afterwards.
SELECT 'main table BEFORE' AS Stage, COUNT_BIG(*) AS Rows_,
       CHECKSUM_AGG(CHECKSUM(Id, Author, [Text], Category, CreatedAt, IsDeleted)) AS Chk
FROM dbo.Quotes;
GO
DROP TABLE IF EXISTS dbo.QuotesWriteHeap;
DROP TABLE IF EXISTS dbo.QuotesWriteIndexed;
CREATE TABLE dbo.QuotesWriteHeap
    (Id INT NOT NULL, Author NVARCHAR(100) NOT NULL, [Text] NVARCHAR(500) NOT NULL,
     Category NVARCHAR(50) NOT NULL, CreatedAt DATETIME2(0) NOT NULL, IsDeleted BIT NOT NULL);
CREATE TABLE dbo.QuotesWriteIndexed
    (Id INT NOT NULL, Author NVARCHAR(100) NOT NULL, [Text] NVARCHAR(500) NOT NULL,
     Category NVARCHAR(50) NOT NULL, CreatedAt DATETIME2(0) NOT NULL, IsDeleted BIT NOT NULL);
INSERT dbo.QuotesWriteHeap    (Id, Author, [Text], Category, CreatedAt, IsDeleted)
    SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM dbo.Quotes;
INSERT dbo.QuotesWriteIndexed (Id, Author, [Text], Category, CreatedAt, IsDeleted)
    SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM dbo.Quotes;
CREATE UNIQUE CLUSTERED INDEX CIX_QuotesWriteIndexed_Id ON dbo.QuotesWriteIndexed (Id);
CREATE NONCLUSTERED INDEX IX_QuotesWriteIndexed_Author    ON dbo.QuotesWriteIndexed (Author);
CREATE NONCLUSTERED INDEX IX_QuotesWriteIndexed_CreatedAt ON dbo.QuotesWriteIndexed (CreatedAt);
GO
-- Workload: new Ids 100001..110000. Author/Text/Category are borrowed from existing rows chosen by a
-- fixed formula, so new authors land all over the Author index (random inserts = realistic page splits),
-- while CreatedAt and Id keep increasing (append-style inserts).
DROP TABLE IF EXISTS #Workload;
CREATE TABLE #Workload
    (Id INT NOT NULL PRIMARY KEY, Author NVARCHAR(100) NOT NULL, [Text] NVARCHAR(500) NOT NULL,
     Category NVARCHAR(50) NOT NULL, CreatedAt DATETIME2(0) NOT NULL, IsDeleted BIT NOT NULL);
DECLARE @maxCreated DATETIME2(0) = (SELECT MAX(CreatedAt) FROM dbo.Quotes);
INSERT #Workload (Id, Author, [Text], Category, CreatedAt, IsDeleted)
SELECT 100000 + w.N, s.Author, s.[Text], s.Category, DATEADD(SECOND, w.N * 30, @maxCreated), 0
FROM (SELECT TOP (10000) CAST(ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS INT) AS N
      FROM sys.all_columns AS a CROSS JOIN sys.all_columns AS b) AS w
JOIN dbo.Quotes AS s ON s.Id = CAST((CAST(w.N AS BIGINT) * 7919) % 100000 AS INT) + 1;
GO
IF (SELECT COUNT(*) FROM #Workload) <> 10000 THROW 50022, 'Workload must hold 10000 rows.', 1;
DROP TABLE IF EXISTS #Results;
CREATE TABLE #Results (Run INT NOT NULL, Mode VARCHAR(10) NOT NULL, Target SYSNAME NOT NULL,
                       Ms DECIMAL(12,3) NOT NULL, LogBytes BIGINT NOT NULL);
GO
CREATE OR ALTER PROCEDURE #RunInsert @Target SYSNAME, @Mode VARCHAR(10), @Run INT AS
BEGIN
    SET NOCOUNT ON;
    -- @Target is only ever one of two fixed names (whitelisted); it is never taken from user input.
    IF @Target NOT IN (N'QuotesWriteHeap', N'QuotesWriteIndexed') THROW 50023, 'Bad target.', 1;
    DECLARE @tbl NVARCHAR(300) = N'dbo.' + QUOTENAME(@Target);
    DECLARE @cols NVARCHAR(200) = N'(Id, Author, [Text], Category, CreatedAt, IsDeleted)';
    DECLARE @sql NVARCHAR(MAX) = CASE @Mode
        WHEN 'batch' THEN N'INSERT ' + @tbl + N' ' + @cols +
             N' SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM #Workload;'
        ELSE N'DECLARE @i INT = 100001; WHILE @i <= 102000 BEGIN INSERT ' + @tbl + N' ' + @cols +
             N' SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM #Workload WHERE Id = @i; SET @i += 1; END;'
        END;
    DECLARE @t0 DATETIME2(7), @t1 DATETIME2(7), @log BIGINT;
    BEGIN TRAN;
    SET @t0 = SYSDATETIME();
    EXEC sys.sp_executesql @sql;
    SET @t1 = SYSDATETIME();
    SELECT @log = dt.database_transaction_log_bytes_used
    FROM sys.dm_tran_database_transactions AS dt
    WHERE dt.transaction_id = (SELECT transaction_id FROM sys.dm_tran_current_transaction)
      AND dt.database_id = DB_ID();
    ROLLBACK;
    IF @Run > 0
        INSERT #Results (Run, Mode, Target, Ms, LogBytes)
        VALUES (@Run, @Mode, @Target, DATEDIFF_BIG(MICROSECOND, @t0, @t1) / 1000.0, @log);
END;
GO
DECLARE @r INT = 0;
WHILE @r <= 7                                   -- run 0 = warm-up (discarded), runs 1..7 are recorded
BEGIN
    IF @r % 2 = 0
    BEGIN
        EXEC #RunInsert N'QuotesWriteHeap',    'batch',    @r;
        EXEC #RunInsert N'QuotesWriteIndexed', 'batch',    @r;
        EXEC #RunInsert N'QuotesWriteHeap',    'rowbyrow', @r;
        EXEC #RunInsert N'QuotesWriteIndexed', 'rowbyrow', @r;
    END
    ELSE
    BEGIN
        EXEC #RunInsert N'QuotesWriteIndexed', 'batch',    @r;
        EXEC #RunInsert N'QuotesWriteHeap',    'batch',    @r;
        EXEC #RunInsert N'QuotesWriteIndexed', 'rowbyrow', @r;
        EXEC #RunInsert N'QuotesWriteHeap',    'rowbyrow', @r;
    END
    SET @r += 1;
END;
GO
PRINT '=== Raw measurements (7 recorded runs each) ===';
SELECT Mode, Target, Run, Ms, LogBytes FROM #Results ORDER BY Mode, Target, Run;
GO
PRINT '=== Median per mode and target ===';
;WITH m AS
(
    SELECT DISTINCT Mode, Target,
           PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY Ms)       OVER (PARTITION BY Mode, Target) AS MedianMs,
           MIN(Ms)                                               OVER (PARTITION BY Mode, Target) AS MinMs,
           MAX(Ms)                                               OVER (PARTITION BY Mode, Target) AS MaxMs,
           PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY LogBytes) OVER (PARTITION BY Mode, Target) AS MedianLogBytes
    FROM #Results
)
SELECT h.Mode,
       CAST(h.MedianMs AS DECIMAL(12,1))  AS HeapMedianMs,   CAST(i.MedianMs AS DECIMAL(12,1)) AS IndexedMedianMs,
       CAST(i.MedianMs - h.MedianMs AS DECIMAL(12,1))                         AS ExtraMs,
       CAST(100.0 * (i.MedianMs - h.MedianMs) / h.MedianMs AS DECIMAL(10,1))  AS TimeOverheadPct,
       CAST(h.MinMs AS DECIMAL(12,1)) AS HeapMin, CAST(h.MaxMs AS DECIMAL(12,1)) AS HeapMax,
       CAST(i.MinMs AS DECIMAL(12,1)) AS IdxMin,  CAST(i.MaxMs AS DECIMAL(12,1)) AS IdxMax,
       CAST(h.MedianLogBytes AS BIGINT) AS HeapLogBytes, CAST(i.MedianLogBytes AS BIGINT) AS IndexedLogBytes,
       CAST(100.0 * (i.MedianLogBytes - h.MedianLogBytes) / h.MedianLogBytes AS DECIMAL(10,1)) AS LogOverheadPct
FROM m AS h JOIN m AS i ON i.Mode = h.Mode AND i.Target = N'QuotesWriteIndexed'
WHERE h.Target = N'QuotesWriteHeap'
ORDER BY h.Mode;
GO
PRINT '=== Integrity: side tables back to 100000 rows, main table unchanged ===';
SELECT 'heap table' AS T, COUNT_BIG(*) AS Rows_ FROM dbo.QuotesWriteHeap
UNION ALL SELECT 'indexed table', COUNT_BIG(*) FROM dbo.QuotesWriteIndexed;
SELECT 'main table AFTER' AS Stage, COUNT_BIG(*) AS Rows_,
       CHECKSUM_AGG(CHECKSUM(Id, Author, [Text], Category, CreatedAt, IsDeleted)) AS Chk
FROM dbo.Quotes;
GO
PRINT '=== Storage of the two side tables (used pages) ===';
SELECT OBJECT_NAME(ps.object_id) AS TableName, SUM(ps.used_page_count) AS UsedPages
FROM sys.dm_db_partition_stats AS ps
WHERE ps.object_id IN (OBJECT_ID(N'dbo.QuotesWriteHeap'), OBJECT_ID(N'dbo.QuotesWriteIndexed'))
GROUP BY ps.object_id ORDER BY TableName;
GO
