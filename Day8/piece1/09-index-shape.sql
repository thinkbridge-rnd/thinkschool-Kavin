-- Day 8 Piece 1 - Step 9: size and depth of each index (supports the "levels per lookup" explanation).
-- index_depth = number of page levels from root to leaf = logical reads for one single-row seek.
SET NOCOUNT ON;
USE d8_piece1;
GO
SELECT i.name, s.index_depth, s.page_count AS leaf_pages, s.avg_record_size_in_bytes
FROM sys.dm_db_index_physical_stats(DB_ID(), OBJECT_ID(N'dbo.Quotes'), NULL, NULL, 'DETAILED') AS s
JOIN sys.indexes AS i ON i.object_id = s.object_id AND i.index_id = s.index_id
WHERE s.index_level = 0
ORDER BY i.index_id;
-- Row count per occasional author (Idx 40-79 in 02-generate-data.sql are not individually selectable here,
-- so show the overall range of per-author counts instead).
SELECT MIN(c) AS min_rows_per_author, MAX(c) AS max_rows_per_author
FROM (SELECT COUNT(*) AS c FROM dbo.Quotes GROUP BY Author HAVING COUNT(*) < 1000) AS t;
GO
