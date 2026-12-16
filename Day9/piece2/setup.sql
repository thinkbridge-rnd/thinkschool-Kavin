-- Day 9 Piece 2 - SETUP (run once, in any session).
-- Only creates the dedicated table dbo.DeadlockAccounts in ThinkschoolDay9. Nothing else is touched or dropped.
-- If the database is missing it is created (it already exists from Piece 1).

-- 1. Make sure the exercise database exists (never dropped by these scripts)
IF DB_ID(N'ThinkschoolDay9') IS NULL
    CREATE DATABASE ThinkschoolDay9;
GO

USE ThinkschoolDay9;
GO

-- 2. Create the table only if it does not exist yet
IF OBJECT_ID(N'dbo.DeadlockAccounts', N'U') IS NULL
    CREATE TABLE dbo.DeadlockAccounts (
        AccountId INT           NOT NULL PRIMARY KEY,
        Balance   DECIMAL(18,2) NOT NULL
    );
GO

-- 3. Load the deterministic starting data (see reset-data.sql, which does the same)
SET NOCOUNT ON;
BEGIN TRANSACTION;
    DELETE FROM dbo.DeadlockAccounts;   -- this table only
    INSERT INTO dbo.DeadlockAccounts (AccountId, Balance) VALUES (1, 1000.00), (2, 2000.00);
COMMIT TRANSACTION;

SELECT AccountId, Balance FROM dbo.DeadlockAccounts ORDER BY AccountId;   -- expect 1000.00 and 2000.00
