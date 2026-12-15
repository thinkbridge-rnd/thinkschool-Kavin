-- Day 8 Piece 2 - Step 3: create the covering index.
-- Id is NOT listed in INCLUDE on purpose: every non-clustered index row automatically stores the
-- clustered index key (Id, the row locator), so Id is already available at the leaf level.
SET NOCOUNT ON;
USE d8_piece2;
GO
CREATE NONCLUSTERED INDEX IX_Quotes_Author_Covering
ON dbo.Quotes (Author)
INCLUDE ([Text], Category, CreatedAt, IsDeleted);
GO
-- Size of every index on the table after the change (used pages).
SELECT i.index_id, i.type_desc, i.name, ps.used_page_count AS used_pages
FROM sys.indexes AS i
JOIN sys.dm_db_partition_stats AS ps ON ps.object_id = i.object_id AND ps.index_id = i.index_id
WHERE i.object_id = OBJECT_ID(N'dbo.Quotes')
ORDER BY i.index_id;
GO
