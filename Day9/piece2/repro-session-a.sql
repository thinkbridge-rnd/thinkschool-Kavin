-- Day 9 Piece 2 - REPRODUCE THE DEADLOCK: SESSION A (query window 1).
-- Run the numbered sections in the order shown in the README. Select ONE section, execute it, then follow
-- the "switch" instruction. Session A locks Account 1 first, then wants Account 2.
--
-- Execution order across both windows:
--   A-1  ->  B-1  ->  A-2 (blocks, keep waiting)  ->  B-2 (deadlock is detected)  ->  A finishes  ->  A-3
USE ThinkschoolDay9;
GO

-- ===== A-0: identify this window and make sure it is clean (run first, note the SPID) =====
SELECT @@SPID AS session_a_spid, @@TRANCOUNT AS open_transactions;   -- must be 0; B's window must show a different SPID
GO

-- ===== A-1: lock Account 1 =====
SET DEADLOCK_PRIORITY NORMAL;     -- A is the more important session, so B (LOW) will be the victim
IF @@TRANCOUNT <> 0 THROW 50001, 'Session A already has an open transaction. ROLLBACK first.', 1;
BEGIN TRANSACTION;
    UPDATE dbo.DeadlockAccounts WITH (ROWLOCK) SET Balance = Balance - 100 WHERE AccountId = 1;
-- >>> SWITCH to the Session B window and run B-1.

-- ===== A-2: now ask for Account 2 (B already holds it) - THIS STATEMENT BLOCKS =====
-- Run only after B-1 has finished. The window will show "Executing..." - that is expected. Do NOT cancel.
-- >>> SWITCH to the Session B window and run B-2 while this is waiting.
    UPDATE dbo.DeadlockAccounts WITH (ROWLOCK) SET Balance = Balance + 100 WHERE AccountId = 2;
-- SQL Server detects the cycle and kills B (the LOW priority victim). A's UPDATE then completes.

-- ===== A-3: finish =====
COMMIT TRANSACTION;
SELECT AccountId, Balance FROM dbo.DeadlockAccounts ORDER BY AccountId;   -- expect 900.00 and 2100.00
SELECT @@SPID AS session_a_spid, @@TRANCOUNT AS open_transactions;         -- expect 0

-- ===== Cleanup if something went wrong (safe to run any time in THIS window) =====
-- IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
