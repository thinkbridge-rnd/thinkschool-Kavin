-- Isolated exercise database d7_piece2 (SQL Server 2022). Not the application schema:
-- like Piece 1, dbo.Quotes adds CreatedAt datetime2 NOT NULL. All timestamps are literals
-- (no GETDATE()), so results are repeatable. Only this database is dropped and created.
--
-- Cases covered (Id = insertion order):
--   Alice  1-6    same-day quotes (1,2); identical timestamps (3,4); soft-deleted quote 5 between 4 and 6
--   Bob    7-10   23:59 -> 00:01 two minutes apart but on different calendar days; then a same-day quote
--   Carol  11     single-quote author
--   Dave   12-13  one deleted + one active -> behaves as a single-quote author
--   Erin   14-15  every quote deleted -> must not appear
--   Frank  16-18  Id order differs from time order (16 is the latest); 17 and 18 share a timestamp
--   Grace  19-21  23:59:59 vs 00:00:00 one second apart across midnight; same-day quote 19 -> 20
--   Heidi  22-23  gap across a year boundary
IF DB_ID('d7_piece2') IS NOT NULL
BEGIN
    ALTER DATABASE d7_piece2 SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE d7_piece2;
END
CREATE DATABASE d7_piece2;
GO
USE d7_piece2;
CREATE TABLE dbo.Quotes (
    Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Quotes PRIMARY KEY,
    Author nvarchar(200) NOT NULL,
    [Text] nvarchar(1000) NOT NULL,
    IsDeleted bit NOT NULL,
    OwnerId nvarchar(100) NULL,
    CreatedAt datetime2 NOT NULL);
GO
INSERT dbo.Quotes (Author, [Text], IsDeleted, CreatedAt) VALUES
('Alice', 'A1',                 0, '2026-01-01T09:00:00'),
('Alice', 'A2 same day',        0, '2026-01-01T17:30:00'),
('Alice', 'A3 tie',             0, '2026-01-03T00:10:00'),
('Alice', 'A4 tie',             0, '2026-01-03T00:10:00'),
('Alice', 'A5 deleted',         1, '2026-01-05T12:00:00'),
('Alice', 'A6',                 0, '2026-01-10T08:00:00'),
('Bob',   'B1',                 0, '2026-02-01T23:59:00'),
('Bob',   'B2 after midnight',  0, '2026-02-02T00:01:00'),
('Bob',   'B3 same day',        0, '2026-02-02T12:00:00'),
('Bob',   'B4',                 0, '2026-03-01T10:00:00'),
('Carol', 'C1 single',          0, '2026-01-15T10:00:00'),
('Dave',  'D1 deleted',         1, '2026-01-20T10:00:00'),
('Dave',  'D2 only active',     0, '2026-01-22T10:00:00'),
('Erin',  'E1 deleted',         1, '2026-01-02T08:00:00'),
('Erin',  'E2 deleted',         1, '2026-01-04T08:00:00'),
('Frank', 'F1 latest, lowest Id', 0, '2026-04-10T09:00:00'),
('Frank', 'F2 tie',             0, '2026-04-01T09:00:00'),
('Frank', 'F3 tie',             0, '2026-04-01T09:00:00'),
('Grace', 'G1',                 0, '2026-05-01T00:00:00'),
('Grace', 'G2 23:59:59',        0, '2026-05-01T23:59:59'),
('Grace', 'G3 00:00:00',        0, '2026-05-02T00:00:00'),
('Heidi', 'H1 year end',        0, '2025-12-31T23:00:00'),
('Heidi', 'H2 new year',        0, '2026-01-01T01:00:00');
GO
