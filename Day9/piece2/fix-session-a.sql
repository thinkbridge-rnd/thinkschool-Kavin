-- Day 9 Piece 2 - THE FIX: SESSION A (query window 1).
-- Both sessions now take locks in ASCENDING AccountId order: Account 1 first, then Account 2.
-- Run reset-data.sql first. Use two windows with different SPIDs.
--
-- Execution order:  A-1  ->  B-1 (blocks normally)  ->  A-2 (commits, releases B)  ->  B finishes
USE ThinkschoolDay9;
GO

-- ===== A-0: identify this window (run first) =====
SELECT @@SPID AS session_a_spid, @@TRANCOUNT AS open_transactions;   -- must be 0
GO

-- ===== A-1: lock Account 1 first =====
SET DEADLOCK_PRIORITY NORMAL;
SET LOCK_TIMEOUT -1;                      -- wait as long as needed; a normal wait is fine here
IF @@TRANCOUNT <> 0 THROW 50001, 'Session A already has an open transaction. ROLLBACK first.', 1;
BEGIN TRANSACTION;
    UPDATE dbo.DeadlockAccounts WITH (ROWLOCK) SET Balance = Balance - 100 WHERE AccountId = 1;
-- >>> SWITCH to the Session B window and run B-1. It will wait (that is blocking, not a deadlock). Come back here.

-- ===== A-2: take Account 2, commit (this releases Session B) =====
    UPDATE dbo.DeadlockAccounts WITH (ROWLOCK) SET Balance = Balance + 100 WHERE AccountId = 2;
COMMIT TRANSACTION;
SELECT @@SPID AS session_a_spid, @@TRANCOUNT AS open_transactions;   -- expect 0
-- >>> SWITCH to the Session B window: B-1 now completes. Run B-2 there.

-- Cleanup if something went wrong (safe any time in THIS window):
-- IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
