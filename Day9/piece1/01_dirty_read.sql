-- DIRTY READ. Two query windows: Session A = reader, Session B = writer. Run reset.sql first.
-- Execute each numbered step in the order shown, one at a time (select the block, then execute).
USE ThinkschoolDay9;
GO
/* ===== PART 1 - REPRODUCE: A uses READ UNCOMMITTED ===== */

-- [1] SESSION B
BEGIN TRANSACTION;
UPDATE dbo.Accounts SET Balance = 5000.00 WHERE AccountId = 1;   -- uncommitted, X lock held
SELECT @@SPID AS SessionB;

-- [2] SESSION A
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
BEGIN TRANSACTION;
SELECT @@SPID AS SessionA, Balance FROM dbo.Accounts WHERE AccountId = 1;  -- EXPECT 5000.00 (dirty), no blocking
COMMIT TRANSACTION;

-- [3] SESSION B
ROLLBACK TRANSACTION;                                            -- the 5000.00 never existed

-- [4] SESSION A
SELECT Balance FROM dbo.Accounts WHERE AccountId = 1;            -- EXPECT 1000.00 (A saw a value that vanished)
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;

/* ===== PART 2 - PREVENT: A uses READ COMMITTED (the default) ===== */

-- [5] SESSION B
BEGIN TRANSACTION;
UPDATE dbo.Accounts SET Balance = 5000.00 WHERE AccountId = 1;

-- [6] SESSION A  (BLOCKS: window stays "Executing..." waiting for B's X lock)
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
BEGIN TRANSACTION;
SELECT Balance FROM dbo.Accounts WHERE AccountId = 1;

-- [7] SESSION B  (releases A)
ROLLBACK TRANSACTION;
-- A's SELECT now completes and returns 1000.00 (committed value only).

-- [8] SESSION A
COMMIT TRANSACTION;
-- Stuck? Press Cancel in A, then run ROLLBACK TRANSACTION in both windows, then reset.sql.
