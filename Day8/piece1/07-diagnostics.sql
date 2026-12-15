-- Day 8 Piece 1 - Step 7 (diagnostics): explain the Key Lookups and the "unexpected" scans.
-- Runs after all three indexes exist. No index hints are used anywhere; the optimizer chooses freely.
--   D1  Q2 shape, but only the columns stored in IX_Quotes_Author (Id, Author)  -> covered: no Key Lookup.
--   D2  Same Author predicate, but a very popular author (15% of rows)           -> optimizer ignores the index.
--   D3  CreatedAt range covering one whole year (~15% of rows)                   -> optimizer ignores the index.
SET NOCOUNT ON;
USE d8_piece1;
GO
PRINT '=== D1: Author lookup, covered (Id, Author only) ===';
SET STATISTICS IO ON; SET STATISTICS TIME ON; SET STATISTICS XML ON;
GO
SELECT Id, Author FROM dbo.Quotes WHERE Author = N'Richard Feynman';
GO
SET STATISTICS XML OFF; SET STATISTICS TIME OFF; SET STATISTICS IO OFF;
GO
PRINT '=== D2: Author lookup, popular author (Oscar Wilde), all columns ===';
SET STATISTICS IO ON; SET STATISTICS TIME ON; SET STATISTICS XML ON;
GO
SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM dbo.Quotes WHERE Author = N'Oscar Wilde';
GO
SET STATISTICS XML OFF; SET STATISTICS TIME OFF; SET STATISTICS IO OFF;
GO
PRINT '=== D3: CreatedAt range of one year, all columns ===';
SET STATISTICS IO ON; SET STATISTICS TIME ON; SET STATISTICS XML ON;
GO
SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM dbo.Quotes WHERE CreatedAt >= '2025-01-01' AND CreatedAt < '2026-01-01';
GO
SET STATISTICS XML OFF; SET STATISTICS TIME OFF; SET STATISTICS IO OFF;
GO
PRINT '=== Table size reference (pages) ===';
SELECT i.name, i.type_desc, ps.used_page_count AS used_pages
FROM sys.indexes AS i JOIN sys.dm_db_partition_stats AS ps ON ps.object_id = i.object_id AND ps.index_id = i.index_id
WHERE i.object_id = OBJECT_ID(N'dbo.Quotes') ORDER BY i.index_id;
GO
