-- NON-REPEATABLE READ. Session A reads the same row twice in one transaction. Run reset.sql first.
USE ThinkschoolDay9;
GO
/* ===== PART 1 - REPRODUCE: A uses READ COMMITTED ===== */

-- [1] SESSION A
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
BEGIN TRANSACTION;
SELECT @@SPID AS SessionA, Balance AS FirstRead FROM dbo.Accounts WHERE AccountId = 1;   -- 1000.00
-- (the S lock is released as soon as the row is read, so B will not be blocked)

-- [2] SESSION B
SELECT @@SPID AS SessionB;
BEGIN TRANSACTION;
UPDATE dbo.Accounts SET Balance = 1500.00 WHERE AccountId = 1;   -- NOT blocked
COMMIT TRANSACTION;

-- [3] SESSION A
SELECT Balance AS SecondRead FROM dbo.Accounts WHERE AccountId = 1;   -- EXPECT 1500.00 (differs from FirstRead)
COMMIT TRANSACTION;

-- Run reset.sql now.

/* ===== PART 2 - PREVENT: A uses REPEATABLE READ ===== */

-- [4] SESSION A
SET TRANSACTION ISOLATION LEVEL REPEATABLE READ;
BEGIN TRANSACTION;
SELECT Balance AS FirstRead FROM dbo.Accounts WHERE AccountId = 1;   -- 1000.00, S lock HELD until COMMIT

-- [5] SESSION B  (BLOCKS on A's S lock)
BEGIN TRANSACTION;
UPDATE dbo.Accounts SET Balance = 1500.00 WHERE AccountId = 1;

-- [6] SESSION A
SELECT Balance AS SecondRead FROM dbo.Accounts WHERE AccountId = 1;  -- EXPECT 1000.00 (same as FirstRead); B still waiting
COMMIT TRANSACTION;                                                  -- releases B

-- [7] SESSION B  (its UPDATE has now completed)
COMMIT TRANSACTION;
SELECT Balance FROM dbo.Accounts WHERE AccountId = 1;                -- 1500.00

-- [8] SESSION A
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
-- Stuck? Cancel B's query, ROLLBACK in B, COMMIT/ROLLBACK in A, then reset.sql.
