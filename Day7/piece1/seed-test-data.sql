-- Isolated exercise schema (throwaway DB d7_quotes), NOT the application schema.
-- Differs from dbo.Quotes in the InitialSqlServer migration by one added column:
-- CreatedAt datetime2 NOT NULL. Timestamps are seeded deterministically (no GETDATE()).
-- Special cases:
--   Alice: Id 37 is the highest active Id but was created EARLIER (backfill) -> latest is Id 33.
--          Id 35 is newer than everything but soft-deleted -> must be ignored.
--   Bob:   Ids 34 and 36 share the same CreatedAt -> Id DESC breaks the tie (Id 36 wins).
--   Alice and Bob both have 6 active quotes -> count tie broken by Author ASC.
--   Mallory: only soft-deleted quotes -> must not appear.
--   13 authors in total, so TOP 10 cuts Karl and Liam.
IF DB_ID('d7_quotes') IS NOT NULL DROP DATABASE d7_quotes;
CREATE DATABASE d7_quotes;
GO
USE d7_quotes;
CREATE TABLE dbo.Quotes (
    Id int IDENTITY(1,1) PRIMARY KEY,
    Author nvarchar(200) NOT NULL,
    [Text] nvarchar(1000) NOT NULL,
    IsDeleted bit NOT NULL,
    OwnerId nvarchar(100) NULL,
    CreatedAt datetime2 NOT NULL);
GO
DECLARE @t0 datetime2 = '2026-01-01T00:00:00';
INSERT dbo.Quotes (Author,[Text],IsDeleted,CreatedAt) VALUES
('Alice','A1',0,DATEADD(MINUTE,1,@t0)),('Bob','B1',0,DATEADD(MINUTE,2,@t0)),('Carol','C1',0,DATEADD(MINUTE,3,@t0)),
('Dave','D1',0,DATEADD(MINUTE,4,@t0)),('Erin','E1',0,DATEADD(MINUTE,5,@t0)),('Frank','F1',0,DATEADD(MINUTE,6,@t0)),
('Grace','G1',0,DATEADD(MINUTE,7,@t0)),('Heidi','H1',0,DATEADD(MINUTE,8,@t0)),('Ivan','I1',0,DATEADD(MINUTE,9,@t0)),
('Judy','J1',0,DATEADD(MINUTE,10,@t0)),('Karl','K1',0,DATEADD(MINUTE,11,@t0)),('Liam','L1',0,DATEADD(MINUTE,12,@t0)),
('Mallory','M1-deleted',1,DATEADD(MINUTE,13,@t0)),('Mallory','M2-deleted',1,DATEADD(MINUTE,14,@t0)),
('Alice','A2',0,DATEADD(MINUTE,15,@t0)),('Bob','B2',0,DATEADD(MINUTE,16,@t0)),('Carol','C2',0,DATEADD(MINUTE,17,@t0)),
('Dave','D2',0,DATEADD(MINUTE,18,@t0)),('Erin','E2',0,DATEADD(MINUTE,19,@t0)),('Frank','F2',0,DATEADD(MINUTE,20,@t0)),
('Grace','G2',0,DATEADD(MINUTE,21,@t0)),('Heidi','H2',0,DATEADD(MINUTE,22,@t0)),
('Alice','A3',0,DATEADD(MINUTE,23,@t0)),('Bob','B3',0,DATEADD(MINUTE,24,@t0)),('Carol','C3',0,DATEADD(MINUTE,25,@t0)),
('Dave','D3',0,DATEADD(MINUTE,26,@t0)),('Erin','E3',0,DATEADD(MINUTE,27,@t0)),('Frank','F3',0,DATEADD(MINUTE,28,@t0)),
('Alice','A4',0,DATEADD(MINUTE,29,@t0)),('Bob','B4',0,DATEADD(MINUTE,30,@t0)),('Carol','C4',0,DATEADD(MINUTE,31,@t0)),
('Dave','D4',0,DATEADD(MINUTE,32,@t0)),
('Alice','A5-latest-active',0,DATEADD(MINUTE,40,@t0)),      -- Id 33
('Bob','B5-tie-a',0,DATEADD(MINUTE,41,@t0)),                -- Id 34
('Alice','A6-deleted-newest',1,DATEADD(MINUTE,50,@t0)),     -- Id 35
('Bob','B6-tie-b-wins-by-Id',0,DATEADD(MINUTE,41,@t0)),     -- Id 36 (same CreatedAt as Id 34)
('Alice','A0-backfilled-highest-Id',0,DATEADD(MINUTE,0,@t0)); -- Id 37
GO
