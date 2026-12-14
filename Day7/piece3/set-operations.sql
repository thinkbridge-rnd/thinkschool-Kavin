-- Day 7 Piece 3: set operations from a spec (SQL Server 2022, database d7_piece3; see seed-test-data.sql).
-- Every requirement counts ACTIVE quotes only (IsDeleted = 0). Identity is AuthorId, never the name.

-- 1. Authors with at least one active quote and no tags on any active quote.
--    EXCEPT removes every author that has a tagged active quote; authors without quotes are never on the left side.
SELECT a.AuthorId, a.Name
FROM dbo.Authors AS a
WHERE a.AuthorId IN (
    SELECT q.AuthorId FROM dbo.Quotes AS q WHERE q.IsDeleted = 0
    EXCEPT
    SELECT q.AuthorId FROM dbo.Quotes AS q
    JOIN dbo.QuoteTags AS qt ON qt.QuoteId = q.QuoteId
    WHERE q.IsDeleted = 0
)
ORDER BY a.AuthorId;

-- 2. Authors with active quotes in BOTH the 'classic' and the 'modern' category.
SELECT a.AuthorId, a.Name
FROM dbo.Authors AS a
WHERE a.AuthorId IN (
    SELECT q.AuthorId FROM dbo.Quotes AS q
    JOIN dbo.Categories AS c ON c.CategoryId = q.CategoryId
    WHERE q.IsDeleted = 0 AND c.Name = N'classic'
    INTERSECT
    SELECT q.AuthorId FROM dbo.Quotes AS q
    JOIN dbo.Categories AS c ON c.CategoryId = q.CategoryId
    WHERE q.IsDeleted = 0 AND c.Name = N'modern'
)
ORDER BY a.AuthorId;

-- 3. Distinct tag names on active quotes in 'classic' or 'modern'. UNION removes duplicates
--    (within and across the two branches); UNION ALL would keep them (see results.md).
SELECT t.Name
FROM dbo.Quotes AS q
JOIN dbo.Categories AS c ON c.CategoryId = q.CategoryId
JOIN dbo.QuoteTags AS qt ON qt.QuoteId = q.QuoteId
JOIN dbo.Tags AS t ON t.TagId = qt.TagId
WHERE q.IsDeleted = 0 AND c.Name = N'classic'
UNION
SELECT t.Name
FROM dbo.Quotes AS q
JOIN dbo.Categories AS c ON c.CategoryId = q.CategoryId
JOIN dbo.QuoteTags AS qt ON qt.QuoteId = q.QuoteId
JOIN dbo.Tags AS t ON t.TagId = qt.TagId
WHERE q.IsDeleted = 0 AND c.Name = N'modern'
ORDER BY Name;
