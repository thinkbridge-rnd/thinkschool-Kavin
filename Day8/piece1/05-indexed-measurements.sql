-- Day 8 Piece 1 - Step 5: measure ONE query with whatever indexes currently exist. Pass -v Step=N.
-- The same script is run immediately BEFORE and immediately AFTER each index is created.
-- The query text and predicates are identical to 03-baseline-measurements.sql.
SET NOCOUNT ON;
USE d8_piece1;
GO
PRINT '=== Index state ===';
SELECT i.index_id, i.type_desc, i.name FROM sys.indexes AS i WHERE i.object_id = OBJECT_ID(N'dbo.Quotes') ORDER BY i.index_id;
GO
PRINT '=== Q$(Step) ===';
SET STATISTICS IO ON; SET STATISTICS TIME ON; SET STATISTICS XML ON;
GO
IF '$(Step)' = '1'
    SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM dbo.Quotes WHERE Id BETWEEN 50000 AND 50049;
ELSE IF '$(Step)' = '2'
    SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM dbo.Quotes WHERE Author = N'Richard Feynman';
ELSE IF '$(Step)' = '3'
    SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM dbo.Quotes WHERE CreatedAt >= '2024-03-01' AND CreatedAt < '2024-03-04';
GO
SET STATISTICS XML OFF; SET STATISTICS TIME OFF; SET STATISTICS IO OFF;
GO
PRINT '=== Q$(Step) fingerprint ===';
IF '$(Step)' = '1'
    SELECT 'Q1' AS Q, COUNT_BIG(*) AS Rows_, CHECKSUM_AGG(CHECKSUM(Id, Author, [Text], Category, CreatedAt, IsDeleted)) AS Chk, SUM(CAST(Id AS BIGINT)) AS SumId
    FROM dbo.Quotes WHERE Id BETWEEN 50000 AND 50049;
ELSE IF '$(Step)' = '2'
    SELECT 'Q2' AS Q, COUNT_BIG(*) AS Rows_, CHECKSUM_AGG(CHECKSUM(Id, Author, [Text], Category, CreatedAt, IsDeleted)) AS Chk, SUM(CAST(Id AS BIGINT)) AS SumId
    FROM dbo.Quotes WHERE Author = N'Richard Feynman';
ELSE IF '$(Step)' = '3'
    SELECT 'Q3' AS Q, COUNT_BIG(*) AS Rows_, CHECKSUM_AGG(CHECKSUM(Id, Author, [Text], Category, CreatedAt, IsDeleted)) AS Chk, SUM(CAST(Id AS BIGINT)) AS SumId
    FROM dbo.Quotes WHERE CreatedAt >= '2024-03-01' AND CreatedAt < '2024-03-04';
GO
