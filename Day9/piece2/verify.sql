-- Day 9 Piece 2 - VERIFY. Run in a third window after an experiment. Read-only.
USE ThinkschoolDay9;
GO
SET NOCOUNT ON;

-- 1. Balances (after the repro: 900.00 / 2100.00. After the fix from a reset: 1100.00 / 1900.00)
SELECT AccountId, Balance FROM dbo.DeadlockAccounts ORDER BY AccountId;

-- 2. Row count and total (money must be conserved: total 3000.00 with 2 accounts)
SELECT COUNT(*) AS total_accounts, SUM(Balance) AS total_balance FROM dbo.DeadlockAccounts;

-- 3. Sessions with an open transaction (expect no rows)
SELECT session_id, open_transaction_count
FROM sys.dm_exec_sessions
WHERE is_user_process = 1 AND open_transaction_count > 0;

-- 4. Anything still blocked (expect no rows)
SELECT session_id, blocking_session_id, wait_type, wait_time AS wait_ms
FROM sys.dm_exec_requests
WHERE blocking_session_id <> 0;
