-- Day 8 Piece 1 - Step 8 (targeted checks, diagnostic only; not part of the benchmark numbers).
-- Only documented SQL Server features are used here (no trace flags, no hints).
-- Part A: Q2 and Q3 exactly as benchmarked. Compare the STATISTICS IO total with the per-operator
--         ActualLogicalReads in the saved plan, and note WithUnorderedPrefetch="1" on the Nested Loops.
-- Part B: does typing the Q3 dates as DATETIME2 simplify the plan (no Merge Interval branch)?
SET NOCOUNT ON;
USE d8_piece1;
GO
PRINT '=== A1: Q2 as benchmarked ===';
SET STATISTICS IO ON; SET STATISTICS XML ON;
GO
SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM dbo.Quotes WHERE Author = N'Richard Feynman';
GO
SET STATISTICS XML OFF; SET STATISTICS IO OFF;
GO
PRINT '=== A2: Q3 as benchmarked (string date literals) ===';
SET STATISTICS IO ON; SET STATISTICS XML ON;
GO
SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM dbo.Quotes WHERE CreatedAt >= '2024-03-01' AND CreatedAt < '2024-03-04';
GO
SET STATISTICS XML OFF; SET STATISTICS IO OFF;
GO
PRINT '=== B1: Q3 with CAST(... AS DATETIME2(0)) literals ===';
SET STATISTICS IO ON; SET STATISTICS XML ON;
GO
SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM dbo.Quotes
WHERE CreatedAt >= CAST('2024-03-01' AS DATETIME2(0)) AND CreatedAt < CAST('2024-03-04' AS DATETIME2(0));
GO
SET STATISTICS XML OFF; SET STATISTICS IO OFF;
GO
PRINT '=== B2: Q3 as a parameterized query with DATETIME2(0) parameters ===';
SET STATISTICS IO ON; SET STATISTICS XML ON;
GO
EXEC sys.sp_executesql
     N'SELECT Id, Author, [Text], Category, CreatedAt, IsDeleted FROM dbo.Quotes WHERE CreatedAt >= @From AND CreatedAt < @To',
     N'@From DATETIME2(0), @To DATETIME2(0)', @From = '2024-03-01', @To = '2024-03-04';
GO
SET STATISTICS XML OFF; SET STATISTICS IO OFF;
GO
