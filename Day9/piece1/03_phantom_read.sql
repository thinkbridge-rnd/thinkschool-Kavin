-- PHANTOM READ. Range predicate: Amount BETWEEN 100 AND 200 (matches OrderId 1 and 2). Run reset.sql first.
-- Uses IX_Orders_Amount so SERIALIZABLE can take key-range locks.
USE ThinkschoolDay9;
GO
/* ===== PART 1 - REPRODUCE: A uses REPEATABLE READ ===== */

-- [1] SESSION A
SET TRANSACTION ISOLATION LEVEL REPEATABLE READ;
BEGIN TRANSACTION;
SELECT @@SPID AS SessionA;
SELECT OrderId, Amount FROM dbo.Orders WHERE Amount BETWEEN 100 AND 200;   -- 2 rows (1, 2)
-- (locks the existing rows only, not the gaps between them)

-- [2] SESSION B
SELECT @@SPID AS SessionB;
BEGIN TRANSACTION;
INSERT dbo.Orders (OrderId, CustomerId, Amount) VALUES (4, 13, 175.00);   -- NOT blocked
COMMIT TRANSACTION;

-- [3] SESSION A
SELECT OrderId, Amount FROM dbo.Orders WHERE Amount BETWEEN 100 AND 200;   -- EXPECT 3 rows: OrderId 4 is the phantom
COMMIT TRANSACTION;

-- Run reset.sql now.

/* ===== PART 2 - PREVENT: A uses SERIALIZABLE ===== */

-- [4] SESSION A
SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
BEGIN TRANSACTION;
SELECT OrderId, Amount FROM dbo.Orders WHERE Amount BETWEEN 100 AND 200;   -- 2 rows, key-range locks held until COMMIT

-- [5] SESSION B  (BLOCKS: the new key 175.00 falls inside a locked range)
BEGIN TRANSACTION;
INSERT dbo.Orders (OrderId, CustomerId, Amount) VALUES (4, 13, 175.00);

-- (optional, third window, while B is blocked)
-- SELECT resource_type, request_mode, request_status FROM sys.dm_tran_locks
-- WHERE resource_database_id = DB_ID('ThinkschoolDay9') AND resource_type = 'KEY';
-- Expect RangeS-S granted (A) and RangeI-N WAIT (B).

-- [6] SESSION A
SELECT OrderId, Amount FROM dbo.Orders WHERE Amount BETWEEN 100 AND 200;   -- EXPECT still 2 rows
COMMIT TRANSACTION;                                                        -- releases B

-- [7] SESSION B
COMMIT TRANSACTION;

-- [8] SESSION A
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
-- Stuck? Cancel B, ROLLBACK in B, COMMIT in A, then reset.sql.
