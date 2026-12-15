-- Day 8 Piece 1 - Step 4: create exactly ONE index per run. Pass the step number with -v Step=N:
--   1 = unique clustered index on Id        (used by Q1)
--   2 = non-clustered index on Author       (used by Q2)
--   3 = non-clustered index on CreatedAt    (used by Q3)
-- run-all.sh calls this three times and measures the matching query immediately before and after each call.
SET NOCOUNT ON;
USE d8_piece1;
GO
IF '$(Step)' = '1' CREATE UNIQUE CLUSTERED INDEX CIX_Quotes_Id ON dbo.Quotes (Id);
IF '$(Step)' = '2' CREATE NONCLUSTERED INDEX IX_Quotes_Author ON dbo.Quotes (Author);
IF '$(Step)' = '3' CREATE NONCLUSTERED INDEX IX_Quotes_CreatedAt ON dbo.Quotes (CreatedAt);
IF '$(Step)' NOT IN ('1','2','3') THROW 50010, 'Step must be 1, 2 or 3.', 1;
GO
-- Show the index list and size after this step.
SELECT i.index_id, i.type_desc, i.name, i.is_unique,
       SUM(ps.used_page_count) AS used_pages, SUM(ps.row_count) / COUNT(DISTINCT ps.partition_number) AS rows_
FROM sys.indexes AS i
JOIN sys.dm_db_partition_stats AS ps ON ps.object_id = i.object_id AND ps.index_id = i.index_id
WHERE i.object_id = OBJECT_ID(N'dbo.Quotes')
GROUP BY i.index_id, i.type_desc, i.name, i.is_unique
ORDER BY i.index_id;
GO
