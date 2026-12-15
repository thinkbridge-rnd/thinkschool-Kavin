-- Day 8 Piece 1 - Step 3: HEAP baseline for the three queries (no index exists yet).
-- Each query is measured with STATISTICS IO + TIME and an ACTUAL execution plan (STATISTICS XML).
-- After each query a "fingerprint" (row count + order-independent checksum) is taken with the
-- statistics switched off, so we can later prove the result set never changed.
SET NOCOUNT ON;
USE d8_piece1;
GO
PRINT '=== Index state ===';
SELECT i.index_id, i.type_desc, i.name FROM sys.indexes AS i WHERE i.object_id = OBJECT_ID(N'dbo.Quotes');
GO
PRINT '=== Q1: Id range (50 rows) - HEAP ===';
SET STATISTICS IO ON; SET STATISTICS TIME ON; SET STATISTICS XML ON;
GO
SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted
FROM dbo.Quotes
WHERE Id BETWEEN 50000 AND 50049;
GO
SET STATISTICS XML OFF; SET STATISTICS TIME OFF; SET STATISTICS IO OFF;
GO
PRINT '=== Q1 fingerprint ===';
SELECT 'Q1' AS Q, COUNT_BIG(*) AS Rows_, CHECKSUM_AGG(CHECKSUM(Id, Author, [Text], Category, CreatedAt, IsDeleted)) AS Chk, SUM(CAST(Id AS BIGINT)) AS SumId
FROM dbo.Quotes WHERE Id BETWEEN 50000 AND 50049;
GO
PRINT '=== Q2: selective Author lookup - HEAP ===';
SET STATISTICS IO ON; SET STATISTICS TIME ON; SET STATISTICS XML ON;
GO
SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted
FROM dbo.Quotes
WHERE Author = N'Richard Feynman';
GO
SET STATISTICS XML OFF; SET STATISTICS TIME OFF; SET STATISTICS IO OFF;
GO
PRINT '=== Q2 fingerprint ===';
SELECT 'Q2' AS Q, COUNT_BIG(*) AS Rows_, CHECKSUM_AGG(CHECKSUM(Id, Author, [Text], Category, CreatedAt, IsDeleted)) AS Chk, SUM(CAST(Id AS BIGINT)) AS SumId
FROM dbo.Quotes WHERE Author = N'Richard Feynman';
GO
PRINT '=== Q3: selective CreatedAt range (3 days) - HEAP ===';
SET STATISTICS IO ON; SET STATISTICS TIME ON; SET STATISTICS XML ON;
GO
SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted
FROM dbo.Quotes
WHERE CreatedAt >= '2024-03-01' AND CreatedAt < '2024-03-04';
GO
SET STATISTICS XML OFF; SET STATISTICS TIME OFF; SET STATISTICS IO OFF;
GO
PRINT '=== Q3 fingerprint ===';
SELECT 'Q3' AS Q, COUNT_BIG(*) AS Rows_, CHECKSUM_AGG(CHECKSUM(Id, Author, [Text], Category, CreatedAt, IsDeleted)) AS Chk, SUM(CAST(Id AS BIGINT)) AS SumId
FROM dbo.Quotes WHERE CreatedAt >= '2024-03-01' AND CreatedAt < '2024-03-04';
GO
