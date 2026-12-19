-- Constant in GetQuoteSummariesDapperQueryHandler.Sql, bound by Dapper as parameters.
-- Parameters (page 1, size 10): @PreviewLength=80, @Offset=0, @Size=10, @InternalPattern=internal:%, @EntraPattern=entra:%
SELECT
    p.Id                                                  AS Id,
    p.Author                                              AS Author,
    SUBSTRING(p.Text, 1, @PreviewLength)                  AS Preview,
    CAST(CASE WHEN LEN(p.Text + N'.') - 1 > @PreviewLength THEN 1 ELSE 0 END AS bit) AS IsPreviewTruncated,
    CAST(LEN(p.Text + N'.') - 1 AS int)                   AS CharacterCount,
    (SELECT COUNT(*) FROM Collections c
      WHERE EXISTS (SELECT 1 FROM CollectionItems i
                     WHERE i.CollectionId = c.Id AND i.QuoteId = p.Id)) AS CollectionCount,
    CASE WHEN p.OwnerId IS NULL THEN N'unknown'
         WHEN p.OwnerId LIKE @InternalPattern THEN N'internal'
         WHEN p.OwnerId LIKE @EntraPattern THEN N'entra'
         ELSE N'unknown' END                              AS OwnerType
FROM (
    SELECT q.Id, q.Author, q.OwnerId, q.Text COLLATE Latin1_General_100_CI_AS_SC AS Text
    FROM Quotes AS q
    WHERE q.IsDeleted = 0
    ORDER BY q.Id
    OFFSET @Offset ROWS FETCH NEXT @Size ROWS ONLY
) AS p
ORDER BY p.Id
