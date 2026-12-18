-- Day 9 Piece 2 - REPRODUCE THE DEADLOCK: SESSION B (query window 2).
-- Session B locks Account 2 first, then wants Account 1 - the OPPOSITE order of Session A.
-- B runs with DEADLOCK_PRIORITY LOW so SQL Server picks B as the victim.
USE ThinkschoolDay9;
GO

-- ===== B-0: identify this window and make sure it is clean (run first, note the SPID) =====
SELECT @@SPID AS session_b_spid, @@TRANCOUNT AS open_transactions;   -- must be 0 and different from A's SPID
GO

-- ===== B-1: lock Account 2 (run after A-1) =====
SET DEADLOCK_PRIORITY LOW;
IF @@TRANCOUNT <> 0 THROW 50001, 'Session B already has an open transaction. ROLLBACK first.', 1;
BEGIN TRANSACTION;
    UPDATE dbo.DeadlockAccounts WITH (ROWLOCK) SET Balance = Balance - 200 WHERE AccountId = 2;
-- >>> SWITCH to the Session A window and run A-2 (it will block). Then come back here.

-- ===== B-2: ask for Account 1 (A holds it) - this closes the circle =====
-- Run only after A-2 is showing "Executing...".
-- EXPECT: Msg 1205 "Transaction (Process ID n) was deadlocked ... chosen as the deadlock victim."
    UPDATE dbo.DeadlockAccounts WITH (ROWLOCK) SET Balance = Balance + 200 WHERE AccountId = 1;
-- >>> SWITCH to the Session A window: its A-2 statement finishes now. Run A-3 there.

-- ===== B-3: cleanup (run after the error) =====
-- A deadlock victim is already rolled back by SQL Server, so this normally does nothing.
-- It also protects you if B-2 was not reached or failed for another reason.
IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
SELECT @@SPID AS session_b_spid, @@TRANCOUNT AS open_transactions;   -- expect 0
