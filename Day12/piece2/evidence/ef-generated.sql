-- Captured from EF Core 10 for GetQuoteSummariesQuery(page 1, size 10) on SQL Server 2022.
-- Parameters: @p=0, @p1=10
SELECT [q].[Id], [q].[Author], SUBSTRING([q].[Text] COLLATE Latin1_General_100_CI_AS_SC, 0 + 1, 80), CASE
    WHEN CAST(LEN([q].[Text] COLLATE Latin1_General_100_CI_AS_SC + N'.') AS int) - 1 > 80 THEN CAST(1 AS bit)
    ELSE CAST(0 AS bit)
END, CAST(LEN([q].[Text] COLLATE Latin1_General_100_CI_AS_SC + N'.') AS int) - 1, (
    SELECT COUNT(*)
    FROM [Collections] AS [c]
    WHERE EXISTS (
        SELECT 1
        FROM [CollectionItems] AS [c0]
        WHERE [c].[Id] = [c0].[CollectionId] AND [c0].[QuoteId] = [q].[Id])), CASE
    WHEN [q].[OwnerId] IS NULL THEN N'unknown'
    WHEN [q].[OwnerId] LIKE N'internal:%' THEN N'internal'
    WHEN [q].[OwnerId] LIKE N'entra:%' THEN N'entra'
    ELSE N'unknown'
END
FROM [Quotes] AS [q]
WHERE [q].[IsDeleted] = CAST(0 AS bit)
ORDER BY [q].[Id]
OFFSET @p ROWS FETCH NEXT @p1 ROWS ONLY
