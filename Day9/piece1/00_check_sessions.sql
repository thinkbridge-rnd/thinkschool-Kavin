-- Run block 1 in EACH query window first and record the SPID. The two windows MUST show different values.
-- Block 2 is optional diagnostics, run from a third window while a session is blocked.
USE ThinkschoolDay9;
GO
-- Block 1
SELECT @@SPID AS SessionId, DB_NAME() AS CurrentDb, @@TRANCOUNT AS OpenTransactions;

-- Block 2: who is blocked by whom
SELECT r.session_id, r.blocking_session_id, r.wait_type, r.wait_time AS wait_ms, r.status
FROM sys.dm_exec_requests AS r
WHERE r.blocking_session_id <> 0;

-- Block 3: sessions with an open transaction (expect none when finished)
-- transaction_isolation_level: 1=READ UNCOMMITTED 2=READ COMMITTED 3=REPEATABLE READ 4=SERIALIZABLE
SELECT s.session_id, s.open_transaction_count, s.transaction_isolation_level
FROM sys.dm_exec_sessions AS s
WHERE s.is_user_process = 1 AND s.open_transaction_count > 0;
