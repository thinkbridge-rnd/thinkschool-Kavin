-- Day 7 Piece 3: isolated exercise database d7_piece3 (SQL Server 2022).
-- The application schema has no Tags or Categories, so this is a small normalized exercise schema.
-- Only d7_piece3 is dropped and created here. Data is fixed literals, so results are repeatable.
--
-- Assumptions: a quote belongs to exactly one category; Authors.Name is NOT unique (identity is AuthorId);
-- IsDeleted = 1 is a soft delete and every requirement counts active quotes only.
--
-- Cases (AuthorId: name - what it tests):
--   1 Alice  classic + modern, tagged            -> in both categories, has tags
--   2 Bob    only an untagged classic quote      -> no tags
--   3 Carol  two untagged modern quotes          -> no tags, one category
--   4 Dave   one tagged + one untagged (classic) -> mixed: must NOT be "no tags"
--   5 Erin   no quotes at all                    -> must never appear
--   6 Frank  only deleted quotes (one tagged)    -> must never appear
--   7 Sam    classic, tagged     8 Sam  modern, untagged   -> same name, different AuthorId
--   9 Grace  untagged classic + untagged modern  -> no tags AND in both categories
--  10 Heidi  active classic + DELETED modern     -> NOT in both categories
--  11 Ivan   untagged active + deleted tagged    -> a tag on a deleted quote does not count
--  12 Judy   tagged quote in 'poetry'            -> a third category is ignored
-- Tags: wisdom (shared by both categories), life (repeated), tech (modern), ghost (deleted quote only),
--       verse (poetry only), orphan (no quote).
IF DB_ID(N'd7_piece3') IS NOT NULL
BEGIN
    ALTER DATABASE d7_piece3 SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE d7_piece3;
END;
GO
CREATE DATABASE d7_piece3;
GO
USE d7_piece3;
GO
CREATE TABLE dbo.Authors (
    AuthorId int           NOT NULL CONSTRAINT PK_Authors PRIMARY KEY,
    Name     nvarchar(100) NOT NULL
);
CREATE TABLE dbo.Categories (
    CategoryId int          NOT NULL CONSTRAINT PK_Categories PRIMARY KEY,
    Name       nvarchar(50) NOT NULL CONSTRAINT UQ_Categories_Name UNIQUE
);
CREATE TABLE dbo.Tags (
    TagId int          NOT NULL CONSTRAINT PK_Tags PRIMARY KEY,
    Name  nvarchar(50) NOT NULL CONSTRAINT UQ_Tags_Name UNIQUE
);
CREATE TABLE dbo.Quotes (
    QuoteId    int           NOT NULL CONSTRAINT PK_Quotes PRIMARY KEY,
    AuthorId   int           NOT NULL CONSTRAINT FK_Quotes_Authors    REFERENCES dbo.Authors (AuthorId),
    CategoryId int           NOT NULL CONSTRAINT FK_Quotes_Categories REFERENCES dbo.Categories (CategoryId),
    Text       nvarchar(500) NOT NULL,
    IsDeleted  bit           NOT NULL CONSTRAINT DF_Quotes_IsDeleted DEFAULT 0
);
CREATE TABLE dbo.QuoteTags (
    QuoteId int NOT NULL CONSTRAINT FK_QuoteTags_Quotes REFERENCES dbo.Quotes (QuoteId),
    TagId   int NOT NULL CONSTRAINT FK_QuoteTags_Tags   REFERENCES dbo.Tags (TagId),
    CONSTRAINT PK_QuoteTags PRIMARY KEY (QuoteId, TagId)
);
CREATE INDEX IX_Quotes_AuthorId ON dbo.Quotes (AuthorId);
GO
INSERT dbo.Categories (CategoryId, Name) VALUES (1, N'classic'), (2, N'modern'), (3, N'poetry');
INSERT dbo.Authors (AuthorId, Name) VALUES
 (1, N'Alice'), (2, N'Bob'), (3, N'Carol'), (4, N'Dave'), (5, N'Erin'), (6, N'Frank'),
 (7, N'Sam'), (8, N'Sam'), (9, N'Grace'), (10, N'Heidi'), (11, N'Ivan'), (12, N'Judy');
INSERT dbo.Tags (TagId, Name) VALUES
 (1, N'wisdom'), (2, N'life'), (3, N'tech'), (4, N'ghost'), (5, N'verse'), (6, N'orphan');
INSERT dbo.Quotes (QuoteId, AuthorId, CategoryId, Text, IsDeleted) VALUES
 (1,  1,  1, N'Alice classic',               0),
 (2,  1,  2, N'Alice modern',                0),
 (3,  2,  1, N'Bob classic untagged',        0),
 (4,  3,  2, N'Carol modern untagged 1',     0),
 (5,  3,  2, N'Carol modern untagged 2',     0),
 (6,  4,  1, N'Dave classic tagged',         0),
 (7,  4,  1, N'Dave classic untagged',       0),
 (8,  6,  1, N'Frank deleted tagged',        1),
 (9,  6,  2, N'Frank deleted untagged',      1),
 (10, 7,  1, N'Sam (7) classic tagged',      0),
 (11, 8,  2, N'Sam (8) modern untagged',     0),
 (12, 9,  1, N'Grace classic untagged',      0),
 (13, 9,  2, N'Grace modern untagged',       0),
 (14, 10, 1, N'Heidi classic tagged',        0),
 (15, 10, 2, N'Heidi modern deleted',        1),
 (16, 11, 1, N'Ivan classic untagged',       0),
 (17, 11, 1, N'Ivan classic deleted tagged', 1),
 (18, 12, 3, N'Judy poetry tagged',          0);
INSERT dbo.QuoteTags (QuoteId, TagId) VALUES
 (1,1),(1,2),(2,1),(2,3),(6,2),(8,2),(10,1),(14,2),(15,3),(17,4),(18,5);
GO
