# Day 7 Piece 3: Results

Executed on SQL Server 2022 (container `thinkschool-sql`), database `d7_piece3`, with
`sqlcmd -C -I -d d7_piece3 -W -s"|"`. The output below is copied from the real run.
Data: 12 authors, 18 quotes (4 soft-deleted), 6 tags, 3 categories.

## Query 1: authors with active quotes and no tags (EXCEPT)

```
AuthorId|Name
--------|----
2|Bob
3|Carol
8|Sam
9|Grace
11|Ivan
```

| Author | Why |
|---|---|
| Bob 2, Carol 3, Grace 9 | only untagged active quotes |
| Sam 8 | untagged; Sam 7 (tagged) is a different author with the same name |
| Ivan 11 | his only tag is on a deleted quote, which is ignored |
| Not returned: Alice, Heidi, Judy, Sam 7 | have a tag on an active quote |
| Not returned: Dave | mixed tagged and untagged quotes |
| Not returned: Erin, Frank | no quotes / only deleted quotes |

## Query 2: authors in both 'classic' and 'modern' (INTERSECT)

```
AuthorId|Name
--------|----
1|Alice
9|Grace
```

Not returned: Heidi (her modern quote is deleted), Carol (modern only), Dave/Bob (classic only),
Sam 7 and Sam 8 (one category each; matching on the name would wrongly return "Sam"), Judy (poetry).

## Query 3: distinct tags across 'classic' and 'modern' (UNION)

```
Name
----
life
tech
wisdom
```

Not returned: `ghost` (only on a deleted quote), `verse` (only poetry), `orphan` (on no quote).

## UNION vs UNION ALL (Query 3)

```
Op|Rows
--|----
UNION|3
UNION ALL|7
```

`UNION ALL` rows, sorted: life, life, life, tech, wisdom, wisdom, wisdom. The same tag appears once
per active tagged quote and in both categories; `UNION` collapses them to 3.

## Independent verification

Each result was rebuilt with a different technique (script below) and compared in both directions
with `EXCEPT`. `ExtraInSetOp` = in the set-operation result but not in the alternative;
`MissingFromSetOp` = the other way round.

```
Compare|ExtraInSetOp|MissingFromSetOp
-------|------------|----------------
Q1 vs NOT EXISTS|0|0
Q1 vs GROUP BY/HAVING|0|0
Q2 vs EXISTS+EXISTS|0|0
Q2 vs GROUP BY/HAVING|0|0
Q3 vs EXISTS+DISTINCT|0|0
Q3 vs JOIN+DISTINCT|0|0

SamNames|SamAuthorIdsInBoth
1|0

Q1Rows|Q2Rows|Q3Rows|Authors|Quotes
5|2|3|12|18
```

The expected sets were also worked out by hand from the seed comments before running: Q1 = {2,3,8,9,11},
Q2 = {1,9}, Q3 = {life, tech, wisdom}. All matched. SQL Server printed one harmless warning
("Null value is eliminated by an aggregate"), from `COUNT(qt.TagId)` over the LEFT JOIN.

### Verification script

```sql
USE d7_piece3;
SET NOCOUNT ON;
PRINT '== UNION vs UNION ALL (rows returned)';
SELECT 'UNION' AS Op, COUNT(*) AS Rows FROM (
 SELECT t.Name FROM dbo.Quotes q JOIN dbo.Categories c ON c.CategoryId=q.CategoryId JOIN dbo.QuoteTags qt ON qt.QuoteId=q.QuoteId JOIN dbo.Tags t ON t.TagId=qt.TagId WHERE q.IsDeleted=0 AND c.Name=N'classic'
 UNION
 SELECT t.Name FROM dbo.Quotes q JOIN dbo.Categories c ON c.CategoryId=q.CategoryId JOIN dbo.QuoteTags qt ON qt.QuoteId=q.QuoteId JOIN dbo.Tags t ON t.TagId=qt.TagId WHERE q.IsDeleted=0 AND c.Name=N'modern') x
UNION ALL SELECT 'UNION ALL', COUNT(*) FROM (
 SELECT t.Name FROM dbo.Quotes q JOIN dbo.Categories c ON c.CategoryId=q.CategoryId JOIN dbo.QuoteTags qt ON qt.QuoteId=q.QuoteId JOIN dbo.Tags t ON t.TagId=qt.TagId WHERE q.IsDeleted=0 AND c.Name=N'classic'
 UNION ALL
 SELECT t.Name FROM dbo.Quotes q JOIN dbo.Categories c ON c.CategoryId=q.CategoryId JOIN dbo.QuoteTags qt ON qt.QuoteId=q.QuoteId JOIN dbo.Tags t ON t.TagId=qt.TagId WHERE q.IsDeleted=0 AND c.Name=N'modern') y;
PRINT '== UNION ALL rows, sorted';
SELECT Name FROM (
 SELECT t.Name FROM dbo.Quotes q JOIN dbo.Categories c ON c.CategoryId=q.CategoryId JOIN dbo.QuoteTags qt ON qt.QuoteId=q.QuoteId JOIN dbo.Tags t ON t.TagId=qt.TagId WHERE q.IsDeleted=0 AND c.Name=N'classic'
 UNION ALL
 SELECT t.Name FROM dbo.Quotes q JOIN dbo.Categories c ON c.CategoryId=q.CategoryId JOIN dbo.QuoteTags qt ON qt.QuoteId=q.QuoteId JOIN dbo.Tags t ON t.TagId=qt.TagId WHERE q.IsDeleted=0 AND c.Name=N'modern') z ORDER BY Name;

PRINT '== Verification: each alternative vs the set-operation result, both directions; 0 = identical';
SELECT AuthorId INTO #q1 FROM dbo.Authors a WHERE a.AuthorId IN (SELECT q.AuthorId FROM dbo.Quotes q WHERE q.IsDeleted=0 EXCEPT SELECT q.AuthorId FROM dbo.Quotes q JOIN dbo.QuoteTags qt ON qt.QuoteId=q.QuoteId WHERE q.IsDeleted=0);
SELECT AuthorId INTO #q2 FROM dbo.Authors a WHERE a.AuthorId IN (
 SELECT q.AuthorId FROM dbo.Quotes q JOIN dbo.Categories c ON c.CategoryId=q.CategoryId WHERE q.IsDeleted=0 AND c.Name=N'classic'
 INTERSECT SELECT q.AuthorId FROM dbo.Quotes q JOIN dbo.Categories c ON c.CategoryId=q.CategoryId WHERE q.IsDeleted=0 AND c.Name=N'modern');
SELECT Name INTO #q3 FROM (
 SELECT t.Name FROM dbo.Quotes q JOIN dbo.Categories c ON c.CategoryId=q.CategoryId JOIN dbo.QuoteTags qt ON qt.QuoteId=q.QuoteId JOIN dbo.Tags t ON t.TagId=qt.TagId WHERE q.IsDeleted=0 AND c.Name=N'classic'
 UNION SELECT t.Name FROM dbo.Quotes q JOIN dbo.Categories c ON c.CategoryId=q.CategoryId JOIN dbo.QuoteTags qt ON qt.QuoteId=q.QuoteId JOIN dbo.Tags t ON t.TagId=qt.TagId WHERE q.IsDeleted=0 AND c.Name=N'modern') u;

SELECT a.AuthorId INTO #a1 FROM dbo.Authors a WHERE EXISTS (SELECT 1 FROM dbo.Quotes q WHERE q.AuthorId=a.AuthorId AND q.IsDeleted=0)
  AND NOT EXISTS (SELECT 1 FROM dbo.Quotes q JOIN dbo.QuoteTags qt ON qt.QuoteId=q.QuoteId WHERE q.AuthorId=a.AuthorId AND q.IsDeleted=0);
SELECT q.AuthorId INTO #b1 FROM dbo.Quotes q LEFT JOIN dbo.QuoteTags qt ON qt.QuoteId=q.QuoteId WHERE q.IsDeleted=0 GROUP BY q.AuthorId HAVING COUNT(qt.TagId)=0;
SELECT a.AuthorId INTO #a2 FROM dbo.Authors a WHERE EXISTS (SELECT 1 FROM dbo.Quotes q JOIN dbo.Categories c ON c.CategoryId=q.CategoryId WHERE q.AuthorId=a.AuthorId AND q.IsDeleted=0 AND c.Name=N'classic')
  AND EXISTS (SELECT 1 FROM dbo.Quotes q JOIN dbo.Categories c ON c.CategoryId=q.CategoryId WHERE q.AuthorId=a.AuthorId AND q.IsDeleted=0 AND c.Name=N'modern');
SELECT q.AuthorId INTO #b2 FROM dbo.Quotes q JOIN dbo.Categories c ON c.CategoryId=q.CategoryId WHERE q.IsDeleted=0 AND c.Name IN (N'classic',N'modern') GROUP BY q.AuthorId HAVING COUNT(DISTINCT c.Name)=2;
SELECT DISTINCT t.Name INTO #a3 FROM dbo.Tags t WHERE EXISTS (SELECT 1 FROM dbo.QuoteTags qt JOIN dbo.Quotes q ON q.QuoteId=qt.QuoteId JOIN dbo.Categories c ON c.CategoryId=q.CategoryId WHERE qt.TagId=t.TagId AND q.IsDeleted=0 AND c.Name IN (N'classic',N'modern'));
SELECT DISTINCT t.Name INTO #b3 FROM dbo.Tags t JOIN dbo.QuoteTags qt ON qt.TagId=t.TagId JOIN dbo.Quotes q ON q.QuoteId=qt.QuoteId JOIN dbo.Categories c ON c.CategoryId=q.CategoryId WHERE q.IsDeleted=0 AND c.Name IN (N'classic',N'modern');

SELECT 'Q1 vs NOT EXISTS' AS Compare,
  (SELECT COUNT(*) FROM (SELECT AuthorId FROM #q1 EXCEPT SELECT AuthorId FROM #a1) x) AS ExtraInSetOp,
  (SELECT COUNT(*) FROM (SELECT AuthorId FROM #a1 EXCEPT SELECT AuthorId FROM #q1) x) AS MissingFromSetOp
UNION ALL SELECT 'Q1 vs GROUP BY/HAVING',
  (SELECT COUNT(*) FROM (SELECT AuthorId FROM #q1 EXCEPT SELECT AuthorId FROM #b1) x), (SELECT COUNT(*) FROM (SELECT AuthorId FROM #b1 EXCEPT SELECT AuthorId FROM #q1) x)
UNION ALL SELECT 'Q2 vs EXISTS+EXISTS',
  (SELECT COUNT(*) FROM (SELECT AuthorId FROM #q2 EXCEPT SELECT AuthorId FROM #a2) x), (SELECT COUNT(*) FROM (SELECT AuthorId FROM #a2 EXCEPT SELECT AuthorId FROM #q2) x)
UNION ALL SELECT 'Q2 vs GROUP BY/HAVING',
  (SELECT COUNT(*) FROM (SELECT AuthorId FROM #q2 EXCEPT SELECT AuthorId FROM #b2) x), (SELECT COUNT(*) FROM (SELECT AuthorId FROM #b2 EXCEPT SELECT AuthorId FROM #q2) x)
UNION ALL SELECT 'Q3 vs EXISTS+DISTINCT',
  (SELECT COUNT(*) FROM (SELECT Name FROM #q3 EXCEPT SELECT Name FROM #a3) x), (SELECT COUNT(*) FROM (SELECT Name FROM #a3 EXCEPT SELECT Name FROM #q3) x)
UNION ALL SELECT 'Q3 vs JOIN+DISTINCT',
  (SELECT COUNT(*) FROM (SELECT Name FROM #q3 EXCEPT SELECT Name FROM #b3) x), (SELECT COUNT(*) FROM (SELECT Name FROM #b3 EXCEPT SELECT Name FROM #q3) x);
PRINT '== Name trap: Sam (AuthorId 7 and 8) is in both categories by NAME but not by AuthorId';
SELECT (SELECT COUNT(DISTINCT a.Name) FROM dbo.Authors a WHERE a.Name=N'Sam') AS SamNames,
       (SELECT COUNT(*) FROM #q2 WHERE AuthorId IN (7,8)) AS SamAuthorIdsInBoth;
PRINT '== Counts';
SELECT (SELECT COUNT(*) FROM #q1) AS Q1Rows, (SELECT COUNT(*) FROM #q2) AS Q2Rows, (SELECT COUNT(*) FROM #q3) AS Q3Rows,
       (SELECT COUNT(*) FROM dbo.Authors) AS Authors, (SELECT COUNT(*) FROM dbo.Quotes) AS Quotes;
```
