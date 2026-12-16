#!/usr/bin/env bash
# Automated two-session runner for Day 9 Piece 1. Runs INSIDE the thinkschool-sql container, where the
# SA password is already in $MSSQL_SA_PASSWORD (never printed, never written to disk or argv).
#   docker cp Day9/piece1 thinkschool-sql:/tmp/d9 && docker exec thinkschool-sql bash /tmp/d9/run_experiments.sh
# Session A / B = two persistent sqlcmd processes fed through FIFOs (each is one SQL Server session).
# C = short-lived diagnostic connections. Every wait is bounded; the trap kills A/B on any exit, which makes
# SQL Server roll back whatever they still hold. The final check proves zero open transactions.
set -u
SRC=$(cd "$(dirname "$0")" && pwd)
OUT=${OUT:-/tmp/d9-evidence}
WORK=$(mktemp -d)
mkdir -p "$OUT"; : > "$OUT/sessionA.out"; : > "$OUT/sessionB.out"; : > "$OUT/diagnostics.out"; : > "$OUT/run.log"
export SQLCMDPASSWORD=$MSSQL_SA_PASSWORD
SQLCMD=/opt/mssql-tools18/bin/sqlcmd
COMMON=(-S localhost -U sa -C -l 10 -W -s'|')
N=0
APID=""; BPID=""

log()  { echo "$*" | tee -a "$OUT/run.log"; }
c()    { "$SQLCMD" "${COMMON[@]}" -d ThinkschoolDay9 -t 15 -b -Q "$1" "${@:2}"; }
cdiag(){ { echo "### $1"; c "$2"; echo; } >> "$OUT/diagnostics.out" 2>&1; }

cleanup() {
  exec 3>&- 4>&- 2>/dev/null
  kill $APID $BPID 2>/dev/null
  rm -rf "$WORK"
}
trap cleanup EXIT

start_session() { # name fd
  mkfifo "$WORK/$1.in"
  "$SQLCMD" "${COMMON[@]}" -d ThinkschoolDay9 -t 30 < "$WORK/$1.in" >> "$OUT/session$1.out" 2>&1 &
  eval "$1PID=$!"
  if [ "$1" = A ]; then exec 3> "$WORK/A.in"; else exec 4> "$WORK/B.in"; fi
}

fd() { if [ "$1" = A ]; then echo 3; else echo 4; fi; }

wait_marker() { # session marker [seconds]
  local i; for ((i = 0; i < ${3:-20} * 10; i++)); do
    grep -q "$2" "$OUT/session$1.out" && return 0; sleep 0.1
  done
  log "TIMEOUT waiting for $2 in session $1"; exit 1
}

# send SESSION LABEL SQL [async]; sync waits for completion, async returns immediately (statement may block)
send() {
  N=$((N + 1)); local m="DONE_$N" f; f=$(fd "$1")
  log "[$EXP] session $1: $2"
  printf '%s\n' "PRINT '>>> [$EXP] $2';" "$3" "GO" "PRINT '$m';" "GO" >&"$f"
  if [ "${4:-}" = async ]; then LASTM=$m; else wait_marker "$1" "$m"; fi
}

await_blocked() { # expect a blocked request within 10 s, then record evidence
  local i n; for ((i = 0; i < 20; i++)); do
    n=$(c "SET NOCOUNT ON; SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id <> 0" -h -1 | tr -d ' \r')
    [ "${n:-0}" -ge 1 ] && break; sleep 0.5
  done
  [ "${n:-0}" -ge 1 ] || { log "[$EXP] FAIL: expected a blocked request, none seen"; exit 1; }
  cdiag "[$EXP] blocking state (blocked session, blocker, wait type)" \
    "SELECT r.session_id AS blocked_spid, r.blocking_session_id AS blocker_spid, r.wait_type, r.wait_time AS wait_ms, r.wait_resource FROM sys.dm_exec_requests r WHERE r.blocking_session_id <> 0"
  cdiag "[$EXP] locks held/waiting" \
    "SELECT request_session_id AS spid, resource_type, request_mode, request_status FROM sys.dm_tran_locks WHERE resource_database_id = DB_ID() AND resource_type IN ('KEY','RID','PAGE') ORDER BY request_session_id, request_status"
}

check_clean() { # zero open transactions in A, B and the server
  send A "@@TRANCOUNT" "SELECT @@SPID AS spid, @@TRANCOUNT AS trancount_A;"
  send B "@@TRANCOUNT" "SELECT @@SPID AS spid, @@TRANCOUNT AS trancount_B;"
  cdiag "[$EXP] open transactions after experiment (expect 0 rows)" \
    "SELECT session_id, open_transaction_count FROM sys.dm_exec_sessions WHERE is_user_process = 1 AND open_transaction_count > 0"
  local n; n=$(c "SET NOCOUNT ON; SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE is_user_process = 1 AND open_transaction_count > 0" -h -1 | tr -d ' \r')
  log "[$EXP] open transactions (server-wide): $n"
  [ "$n" = 0 ] || { log "[$EXP] FAIL: open transactions remain"; exit 1; }
}

reset() { "$SQLCMD" "${COMMON[@]}" -d ThinkschoolDay9 -t 15 -b -i "$SRC/reset.sql" >> "$OUT/diagnostics.out" 2>&1 || { log "reset failed"; exit 1; }; log "[$EXP] reset.sql OK"; }

# ---------------- setup ----------------
EXP=setup
"$SQLCMD" "${COMMON[@]}" -d master -t 60 -b -i "$SRC/00_setup.sql" > "$OUT/setup.out" 2>&1 || { log "setup failed (see setup.out)"; exit 1; }
log "[setup] 00_setup.sql OK"

start_session A; start_session B
send A "init" "SET LOCK_TIMEOUT 30000; SET NOCOUNT ON; SELECT @@SPID AS sessionA_spid;"
send B "init" "SET LOCK_TIMEOUT 30000; SET NOCOUNT ON; SELECT @@SPID AS sessionB_spid;"
cdiag "sessions A and B (distinct SPIDs)" "SELECT session_id, login_name, program_name, status FROM sys.dm_exec_sessions WHERE is_user_process = 1"
reset

# ---------------- 1. dirty read, READ UNCOMMITTED ----------------
EXP=E1_dirty_read_READ_UNCOMMITTED
send B "[1] update, uncommitted"  "BEGIN TRANSACTION; UPDATE dbo.Accounts SET Balance = 5000.00 WHERE AccountId = 1; SELECT 'B uncommitted' AS note, Balance FROM dbo.Accounts WHERE AccountId = 1;"
send A "[2] read RU"              "SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; BEGIN TRANSACTION; SELECT 'A dirty read' AS note, Balance FROM dbo.Accounts WHERE AccountId = 1; COMMIT TRANSACTION;"
send B "[3] rollback"             "ROLLBACK TRANSACTION;"
send A "[4] re-read after rollback" "SELECT 'A after rollback' AS note, Balance FROM dbo.Accounts WHERE AccountId = 1; SET TRANSACTION ISOLATION LEVEL READ COMMITTED;"
check_clean; reset

# ---------------- 2. dirty read prevented, READ COMMITTED ----------------
EXP=E2_dirty_read_prevented_READ_COMMITTED
send B "[5] update, uncommitted"  "BEGIN TRANSACTION; UPDATE dbo.Accounts SET Balance = 5000.00 WHERE AccountId = 1;"
send A "[6] read RC (should block)" "SET TRANSACTION ISOLATION LEVEL READ COMMITTED; BEGIN TRANSACTION; SELECT 'A read RC' AS note, Balance FROM dbo.Accounts WHERE AccountId = 1;" async
M=$LASTM; await_blocked
send B "[7] rollback (releases A)" "ROLLBACK TRANSACTION;"
wait_marker A "$M"
send A "[8] commit"               "COMMIT TRANSACTION;"
check_clean; reset

# ---------------- 3. non-repeatable read, READ COMMITTED ----------------
EXP=E3_non_repeatable_READ_COMMITTED
send A "[1] first read"  "SET TRANSACTION ISOLATION LEVEL READ COMMITTED; BEGIN TRANSACTION; SELECT 'FirstRead' AS note, Balance FROM dbo.Accounts WHERE AccountId = 1;"
send B "[2] update+commit (not blocked)" "BEGIN TRANSACTION; UPDATE dbo.Accounts SET Balance = 1500.00 WHERE AccountId = 1; COMMIT TRANSACTION;"
send A "[3] second read + commit" "SELECT 'SecondRead' AS note, Balance FROM dbo.Accounts WHERE AccountId = 1; COMMIT TRANSACTION;"
check_clean; reset

# ---------------- 4. non-repeatable prevented, REPEATABLE READ ----------------
EXP=E4_non_repeatable_prevented_REPEATABLE_READ
send A "[4] first read" "SET TRANSACTION ISOLATION LEVEL REPEATABLE READ; BEGIN TRANSACTION; SELECT 'FirstRead' AS note, Balance FROM dbo.Accounts WHERE AccountId = 1;"
send B "[5] update (should block)" "BEGIN TRANSACTION; UPDATE dbo.Accounts SET Balance = 1500.00 WHERE AccountId = 1;" async
M=$LASTM; await_blocked
send A "[6] second read + commit (releases B)" "SELECT 'SecondRead' AS note, Balance FROM dbo.Accounts WHERE AccountId = 1; COMMIT TRANSACTION; SET TRANSACTION ISOLATION LEVEL READ COMMITTED;"
wait_marker B "$M"
send B "[7] commit, read result" "COMMIT TRANSACTION; SELECT 'B committed' AS note, Balance FROM dbo.Accounts WHERE AccountId = 1;"
check_clean; reset

# ---------------- 5. phantom, REPEATABLE READ ----------------
EXP=E5_phantom_REPEATABLE_READ
send A "[1] range read" "SET TRANSACTION ISOLATION LEVEL REPEATABLE READ; BEGIN TRANSACTION; SELECT 'FirstRead' AS note, OrderId, Amount FROM dbo.Orders WHERE Amount BETWEEN 100 AND 200; SELECT 'FirstCount' AS note, COUNT(*) AS cnt FROM dbo.Orders WHERE Amount BETWEEN 100 AND 200;"
send B "[2] insert+commit (not blocked)" "BEGIN TRANSACTION; INSERT dbo.Orders (OrderId, CustomerId, Amount) VALUES (4, 13, 175.00); COMMIT TRANSACTION;"
send A "[3] second range read + commit" "SELECT 'SecondRead' AS note, OrderId, Amount FROM dbo.Orders WHERE Amount BETWEEN 100 AND 200; SELECT 'SecondCount' AS note, COUNT(*) AS cnt FROM dbo.Orders WHERE Amount BETWEEN 100 AND 200; COMMIT TRANSACTION; SET TRANSACTION ISOLATION LEVEL READ COMMITTED;"
check_clean; reset

# ---------------- 6. phantom prevented, SERIALIZABLE ----------------
EXP=E6_phantom_prevented_SERIALIZABLE
send A "[4] range read" "SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; BEGIN TRANSACTION; SELECT 'FirstRead' AS note, OrderId, Amount FROM dbo.Orders WHERE Amount BETWEEN 100 AND 200; SELECT 'FirstCount' AS note, COUNT(*) AS cnt FROM dbo.Orders WHERE Amount BETWEEN 100 AND 200;"
send B "[5] insert (should block)" "BEGIN TRANSACTION; INSERT dbo.Orders (OrderId, CustomerId, Amount) VALUES (4, 13, 175.00);" async
M=$LASTM; await_blocked
send A "[6] second range read + commit (releases B)" "SELECT 'SecondRead' AS note, OrderId, Amount FROM dbo.Orders WHERE Amount BETWEEN 100 AND 200; SELECT 'SecondCount' AS note, COUNT(*) AS cnt FROM dbo.Orders WHERE Amount BETWEEN 100 AND 200; COMMIT TRANSACTION; SET TRANSACTION ISOLATION LEVEL READ COMMITTED;"
wait_marker B "$M"
send B "[7] commit, count after" "COMMIT TRANSACTION; SELECT 'B committed' AS note, COUNT(*) AS cnt FROM dbo.Orders WHERE Amount BETWEEN 100 AND 200;"
check_clean; reset

EXP=final
check_clean
log "ALL EXPERIMENTS COMPLETED"
