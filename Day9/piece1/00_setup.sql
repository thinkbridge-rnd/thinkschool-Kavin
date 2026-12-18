-- Day 9 Piece 1 - one-time setup. Run in ANY session connected to master (or any DB).
-- Creates ThinkschoolDay9, forces READ_COMMITTED_SNAPSHOT OFF, creates tables + range index.
SET NOCOUNT ON;
IF DB_ID(N'ThinkschoolDay9') IS NULL
    CREATE DATABASE ThinkschoolDay9;
GO
-- RCSI must be OFF so READ COMMITTED uses shared locks (blocking) instead of row versions.
-- Only touches the exercise database; ROLLBACK IMMEDIATE disconnects other sessions of THIS db only.
ALTER DATABASE ThinkschoolDay9 SET READ_COMMITTED_SNAPSHOT OFF WITH ROLLBACK IMMEDIATE;
GO
USE ThinkschoolDay9;
GO
IF OBJECT_ID(N'dbo.Accounts') IS NOT NULL DROP TABLE dbo.Accounts;   -- exercise DB only
IF OBJECT_ID(N'dbo.Orders')   IS NOT NULL DROP TABLE dbo.Orders;
GO
CREATE TABLE dbo.Accounts (
    AccountId int           NOT NULL CONSTRAINT PK_Accounts PRIMARY KEY,
    Owner     nvarchar(50)  NOT NULL,
    Balance   decimal(10,2) NOT NULL
);
CREATE TABLE dbo.Orders (
    OrderId    int           NOT NULL CONSTRAINT PK_Orders PRIMARY KEY,
    CustomerId int           NOT NULL,
    Amount     decimal(10,2) NOT NULL
);
-- Phantom-read range query is on Amount. Without this index SERIALIZABLE would lock the whole
-- clustered index/table, which hides how key-range locks work.
CREATE NONCLUSTERED INDEX IX_Orders_Amount ON dbo.Orders (Amount);
GO
-- Deterministic seed data (identical to reset.sql)
INSERT dbo.Accounts (AccountId, Owner, Balance) VALUES (1, N'Alice', 1000.00), (2, N'Bob', 2000.00);
INSERT dbo.Orders (OrderId, CustomerId, Amount) VALUES (1, 10, 100.00), (2, 11, 150.00), (3, 12, 300.00);
GO
-- Verification: is_read_committed_snapshot_on MUST be 0
IF EXISTS (SELECT 1 FROM sys.databases WHERE name = N'ThinkschoolDay9' AND is_read_committed_snapshot_on = 1)
    THROW 50001, 'READ_COMMITTED_SNAPSHOT is ON - demos would not block. Aborting.', 1;
SELECT name, is_read_committed_snapshot_on, snapshot_isolation_state_desc
FROM sys.databases WHERE name = N'ThinkschoolDay9';
SELECT * FROM dbo.Accounts;
SELECT * FROM dbo.Orders;
