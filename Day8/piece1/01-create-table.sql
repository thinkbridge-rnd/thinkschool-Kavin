-- Day 8 Piece 1 - Step 1: isolated database + Quotes table as a HEAP (no indexes at all).
-- Re-runnable: only objects inside d8_piece1 are dropped. No other database is touched.
SET NOCOUNT ON;
IF DB_ID(N'd8_piece1') IS NULL CREATE DATABASE d8_piece1;
GO
USE d8_piece1;
GO
DROP TABLE IF EXISTS dbo.QuotesWriteHeap;
DROP TABLE IF EXISTS dbo.QuotesWriteIndexed;
DROP TABLE IF EXISTS dbo.Quotes;
GO
-- No PRIMARY KEY and no UNIQUE constraint on purpose: either would create an index.
CREATE TABLE dbo.Quotes
(
    Id        INT           NOT NULL,
    Author    NVARCHAR(100) NOT NULL,
    [Text]    NVARCHAR(500) NOT NULL,
    Category  NVARCHAR(50)  NOT NULL,
    CreatedAt DATETIME2(0)  NOT NULL,
    IsDeleted BIT           NOT NULL
);
GO
-- Proof that the table is a heap: index_id 0, type HEAP, and nothing else.
SELECT i.index_id, i.type_desc, i.name
FROM sys.indexes AS i
WHERE i.object_id = OBJECT_ID(N'dbo.Quotes');
GO
