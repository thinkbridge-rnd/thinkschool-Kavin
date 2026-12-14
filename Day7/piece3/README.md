# Day 7 Piece 3: Set Operations from a Spec

## The three requirements
1. **Authors with quotes but no tags:** at least one active quote, and no tag on any active quote.
2. **Authors in both sets:** active quotes in the `classic` category and in the `modern` category.
3. **Combined tag list:** each tag name used on active quotes in `classic` or `modern`, listed once.

"Active" means `IsDeleted = 0`. Authors are identified by `AuthorId`, never by name.

## Why each operator
| Requirement | Operator | Reason |
|---|---|---|
| 1 | `EXCEPT` | "in A but not in B": authors with active quotes, minus authors with a tagged active quote. A mixed author is in both lists, so they drop out. Authors with no quotes are never in A. |
| 2 | `INTERSECT` | "in A and in B": the authors present in both category lists. |
| 3 | `UNION` | "A or B, no repeats": it removes duplicates, so repeated and shared tags appear once. |

## Schema (exercise database `d7_piece3`)
The application database has no tags or categories, so this is a separate normalized exercise schema.
Application code, migrations, Piece 1 and Piece 2 databases are untouched.

```
Authors(AuthorId PK, Name)            -- Name is NOT unique
Categories(CategoryId PK, Name UNIQUE)
Tags(TagId PK, Name UNIQUE)
Quotes(QuoteId PK, AuthorId FK, CategoryId FK, Text, IsDeleted)
QuoteTags(QuoteId FK, TagId FK, PK(QuoteId, TagId))
```

Assumptions: a quote has exactly one category; a quote can have zero or many tags; a soft-deleted quote
counts for nothing (its tags and category are ignored). `seed-test-data.sql` lists every edge case:
authors with no quotes, only untagged quotes, mixed quotes, both categories, one category, same name with
different IDs, shared and repeated tags, deleted quotes, and an author with only deleted quotes.

## Duplicates and NULL
- `UNION`, `INTERSECT` and `EXCEPT` remove duplicate rows. `UNION ALL` keeps them: 7 rows instead of 3 here.
- Set operators treat two NULLs as equal (unlike `=`). No column in these queries is NULL, because
  `AuthorId` and `Name` are `NOT NULL`. If `AuthorId` could be NULL, `NOT IN` would be unsafe;
  `EXCEPT` is not affected by that problem.
- Both sides of a set operator need the same number of columns with compatible types.

## Reproduce
Run from this folder. The password comes from the container's own environment, never typed or committed.
```bash
docker exec -i thinkschool-sql bash -c '/opt/mssql-tools18/bin/sqlcmd -C -I -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -b -i /dev/stdin' < seed-test-data.sql
docker exec -i thinkschool-sql bash -c '/opt/mssql-tools18/bin/sqlcmd -C -I -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -d d7_piece3 -W -s"|" -i /dev/stdin' < set-operations.sql
```
`seed-test-data.sql` drops and recreates **only** `d7_piece3`. The database is left in place for practice.

## Verification evidence
Real output is in `results.md`: Q1 returns 5 authors, Q2 returns 2, Q3 returns 3 tags. Each result was
rebuilt with `NOT EXISTS`, `GROUP BY/HAVING` and `SELECT DISTINCT` and compared in both directions with
`EXCEPT`: 0 extra rows and 0 missing rows in all six comparisons. `UNION` returned 3 rows and `UNION ALL` 7.

## Limitations
- Verified on SQL Server 2022 only; `EXCEPT` and `INTERSECT` differ on other databases (Oracle uses `MINUS`).
- Small data set, so this checks correctness, not performance.
