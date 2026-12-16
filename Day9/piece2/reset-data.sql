-- Day 9 Piece 2 - RESET DATA. Run in a THIRD window (or after A and B have committed/rolled back).
-- Restores Account 1 = 1000.00 and Account 2 = 2000.00. Touches dbo.DeadlockAccounts only.
USE ThinkschoolDay9;
GO
SET NOCOUNT ON;
SET LOCK_TIMEOUT 5000;   -- fail after 5 s instead of hanging if another session still holds locks

-- Guard: never run this inside a transaction that is already open in this window
IF @@TRANCOUNT <> 0
    THROW 50001, 'This window already has an open transaction. Run ROLLBACK first, then re-run reset-data.sql.', 1;

BEGIN TRANSACTION;
    DELETE FROM dbo.DeadlockAccounts;
    INSERT INTO dbo.DeadlockAccounts (AccountId, Balance) VALUES (1, 1000.00), (2, 2000.00);
COMMIT TRANSACTION;

SELECT AccountId, Balance FROM dbo.DeadlockAccounts ORDER BY AccountId;   -- expect 1000.00 and 2000.00
SELECT @@SPID AS this_session, @@TRANCOUNT AS open_transactions;           -- expect 0
