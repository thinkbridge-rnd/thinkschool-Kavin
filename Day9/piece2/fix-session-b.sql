-- Day 9 Piece 2 - THE FIX: SESSION B (query window 2).
-- Session B used to lock Account 2 first. Now it also locks Account 1 first, then Account 2 (same order as A).
USE ThinkschoolDay9;
GO

-- ===== B-0: identify this window (run first) =====
SELECT @@SPID AS session_b_spid, @@TRANCOUNT AS open_transactions;   -- must be 0 and different from A's SPID
GO

-- ===== B-1: ask for Account 1 first (run after A-1) - BLOCKS until A commits =====
-- The window shows "Executing..." - that is normal blocking. It resumes by itself when A commits in A-2.
SET DEADLOCK_PRIORITY NORMAL;
SET LOCK_TIMEOUT -1;
IF @@TRANCOUNT <> 0 THROW 50001, 'Session B already has an open transaction. ROLLBACK first.', 1;
BEGIN TRANSACTION;
    UPDATE dbo.DeadlockAccounts WITH (ROWLOCK) SET Balance = Balance + 200 WHERE AccountId = 1;
-- >>> If this is still waiting, SWITCH to the Session A window and run A-2.

-- ===== B-2: take Account 2, commit (run after B-1 has completed) =====
    UPDATE dbo.DeadlockAccounts WITH (ROWLOCK) SET Balance = Balance - 200 WHERE AccountId = 2;
COMMIT TRANSACTION;
SELECT @@SPID AS session_b_spid, @@TRANCOUNT AS open_transactions;   -- expect 0

-- Cleanup if something went wrong (safe any time in THIS window):
-- IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
