# Day 9 Piece 1 — Isolation levels and read anomalies

## Assessment requirements

Using two sessions on SQL Server 2022 (Docker), reproduce and prevent:

| Anomaly | Reproduce with | Prevent with |
|---|---|---|
| Dirty read (uncommitted update, then rollback) | READ UNCOMMITTED | READ COMMITTED |
| Non-repeatable read (same row read twice, different values) | READ COMMITTED | REPEATABLE READ |
| Phantom read (new row matches the original predicate) | REPEATABLE READ | SERIALIZABLE |

Constraints: separate database `ThinkschoolDay9`, `READ_COMMITTED_SNAPSHOT` OFF, explicit
`BEGIN/COMMIT/ROLLBACK`, deterministic data, an index for the phantom range query, different session IDs, no
transaction left open, expected results kept apart from observed results, no fabricated evidence.

## Files

| File | Purpose |
|---|---|
| `00_setup.sql` | Creates `ThinkschoolDay9`, sets RCSI OFF and verifies it (throws if ON), creates tables, `IX_Orders_Amount`, seed data |
| `00_check_sessions.sql` | Shows `@@SPID` per window, current blockers, sessions with open transactions |
| `01_dirty_read.sql` | Dirty read demo + prevention |
| `02_non_repeatable_read.sql` | Non-repeatable read demo + prevention |
| `03_phantom_read.sql` | Phantom read demo + prevention |
| `run_experiments.sh` | Automated two-session runner that produced `evidence/` |
| `reset.sql` | Restores the seed data (5 s lock timeout, never leaves a transaction open) |

Seed data (`dbo.Accounts`: 1 Alice 1000.00, 2 Bob 2000.00; `dbo.Orders`: 1/100.00, 2/150.00, 3/300.00) is
identical in `00_setup.sql` and `reset.sql`.

## The three anomalies

- **Dirty read** — T1 reads data that T2 has changed but not committed. If T2 rolls back, T1 acted on a value that
  never existed. READ UNCOMMITTED takes no shared locks, so it ignores T2's exclusive lock.
- **Non-repeatable read** — T1 reads a row, T2 updates and commits it, T1 reads it again and gets a different
  value. Under READ COMMITTED the shared lock is released right after the read, so T2 can update.
- **Phantom read** — T1 runs a range query, T2 inserts a row that matches the range and commits, T1 re-runs the
  query and sees an extra row. REPEATABLE READ locks only rows that already exist, not the gaps between them.
  SERIALIZABLE takes key-range locks (needs the index on `Amount`, otherwise it locks far more).

## How to run (manual)

1. Container `thinkschool-sql` (SQL Server 2022, `127.0.0.1:1435`). Use your own credentials in SSMS / Azure Data
   Studio / `sqlcmd`; none are stored in this repo.
2. Run `00_setup.sql` once. Confirm `is_read_committed_snapshot_on = 0`.
3. Open **three** query windows on `ThinkschoolDay9`: **A**, **B**, and **C** (for `reset.sql` / diagnostics).
   Each window is its own session. Run block 1 of `00_check_sessions.sql` in A and B: the SPIDs must differ.
4. Run `reset.sql` in C.
5. Open one demo script (`01`, `02`, `03`). Run the numbered steps `[1]`, `[2]`, ... **in order**, each in the window
   named in its header (select just that block, execute, wait for the result before the next step).
6. Part 1 (reproduce) never blocks. Part 2 (prevent) has one deliberately blocked statement; the step after it
   names the commit/rollback in the other session that releases it.
7. After each part, confirm no transaction is left open (`SELECT @@TRANCOUNT` in A and B should be 0, or run
   block 3 of `00_check_sessions.sql` in C), then run `reset.sql` before the next experiment.

### Execution order and blocking summary

| Script | Part | Order | Blocking | Released by |
|---|---|---|---|---|
| 01 | Reproduce | B update → A read (RU) → B rollback → A re-read | none | — |
| 01 | Prevent | B update → A read (RC) **blocks** → B rollback | A waits on B's X lock | B `ROLLBACK` |
| 02 | Reproduce | A read → B update+commit → A re-read | none | — |
| 02 | Prevent | A read (RR) → B update **blocks** → A re-read → A commit | B waits on A's S lock | A `COMMIT` |
| 03 | Reproduce | A range read → B insert+commit → A re-read | none | — |
| 03 | Prevent | A range read (SER) → B insert **blocks** → A re-read → A commit | B waits on A's range lock | A `COMMIT` |

If a window hangs: press Cancel in the blocked window, `ROLLBACK TRANSACTION` in both windows, then `reset.sql`.
Last resort from C: find the blocker with `00_check_sessions.sql` block 2 and `KILL <spid>` (only your own demo
sessions). Closing a window also rolls its transaction back.

## Isolation-level comparison

| Level | Dirty read | Non-repeatable read | Phantom read | Mechanism |
|---|---|---|---|---|
| READ UNCOMMITTED | possible | possible | possible | no shared locks |
| READ COMMITTED (RCSI OFF) | prevented | possible | possible | S lock released after each read |
| REPEATABLE READ | prevented | prevented | possible | S locks on rows held to end of transaction |
| SERIALIZABLE | prevented | prevented | prevented | key-range locks held to end of transaction |

## Expected vs actual results

Expected = documented SQL Server locking behaviour. Actual = observed on 2026-12-16 against the `thinkschool-sql`
container (SQL Server 2022) with `run_experiments.sh`, which drives two persistent `sqlcmd` sessions (A = SPID 69,
B = SPID 64) plus short diagnostic connections. Raw output is in [`evidence/`](evidence/).

| # | Scenario | Expected | Actual | Result |
|---|---|---|---|---|
| 0 | `is_read_committed_snapshot_on` | 0 | 0 (`evidence/setup.out`) | PASS |
| 0 | A and B session IDs | different | 69 and 64 | PASS |
| 1 | Dirty read, A = READ UNCOMMITTED | A reads 5000.00 unblocked; after B's rollback A reads 1000.00 | A read 5000.00 (B uncommitted), then 1000.00 after rollback | PASS |
| 2 | Dirty read, A = READ COMMITTED | A blocks until B rolls back, then reads 1000.00 | A blocked: SPID 69 waited on SPID 64, `LCK_M_S` (A `KEY S WAIT`, B `KEY X GRANT`); after B `ROLLBACK` A read 1000.00 | PASS |
| 3 | Non-repeatable, A = READ COMMITTED | 1000.00 then 1500.00, B not blocked | FirstRead 1000.00, SecondRead 1500.00 | PASS |
| 4 | Non-repeatable, A = REPEATABLE READ | B blocks; A reads 1000.00 twice; B completes after A commits | B blocked by A (`LCK_M_X`, A `KEY S GRANT`, B `KEY X WAIT`); SecondRead 1000.00; after A's commit B committed, value 1500.00 | PASS |
| 5 | Phantom, A = REPEATABLE READ | 2 rows then 3 rows, B not blocked | 2 rows (OrderId 1, 2), then 3 rows (OrderId 4, 175.00 is the phantom) | PASS |
| 6 | Phantom, A = SERIALIZABLE | B blocks; A still sees 2 rows; B completes after A commits | B blocked by A (`LCK_M_RIn_NL`; A held `RangeS-S` on 4 keys, B `RangeI-N WAIT`); A saw 2 rows twice; B committed, count then 3 | PASS |
| all | Open transactions after each experiment | 0 | 0 in A, B and server-wide after every experiment and at the end | PASS |

Row counts: 2 → 3 (phantom, experiment 5); 2 → 2 (prevented, experiment 6). The blocked waits were released by
B `ROLLBACK` (experiment 2), A `COMMIT` (experiments 4 and 6), exactly as described in the scripts.

### Lowest standard isolation level that prevents each anomaly

| Anomaly | Lowest level that prevents it | Observed |
|---|---|---|
| Dirty read | READ COMMITTED | experiment 2 |
| Non-repeatable read | REPEATABLE READ | experiment 4 |
| Phantom read | SERIALIZABLE | experiment 6 |

(SNAPSHOT / RCSI also prevent them with row versioning, but they are not part of this exercise and RCSI is OFF.)

### Failures and fixes

- No experiment failed. Setup issues met on the way (not experiment failures): my first attempt to create the files
  with a single shell heredoc was rejected by the shell and was redone with the file tool; the runner first
  ignored extra arguments in its `c()` helper (fixed before the run that produced the evidence). Only that one
  complete run exists; it was not cherry-picked from several.
- `evidence/` is from `sqlcmd` sessions, not SSMS windows. `00_check_sessions.sql` and the numbered `.sql` files are
  the manual equivalent; the runner uses the same statements.

### How the evidence was produced

```bash
docker cp Day9/piece1 thinkschool-sql:/tmp/d9
docker exec thinkschool-sql bash /tmp/d9/run_experiments.sh      # password stays inside the container
docker cp thinkschool-sql:/tmp/d9-evidence Day9/piece1/evidence
```

Safety in the runner: every wait is bounded (20 s marker waits, `SET LOCK_TIMEOUT 30000` in A and B, query timeouts
on C), an `EXIT` trap kills the A/B processes so SQL Server rolls back anything left open, and each experiment ends
with a server-wide open-transaction check that aborts the run if it is not 0. The password is read from the
container's `MSSQL_SA_PASSWORD` environment variable via `SQLCMDPASSWORD`; it is not printed or stored, and
`evidence/` was checked for it.

## Limitations and trade-offs

- Behaviour described is for SQL Server with RCSI OFF. With RCSI ON, READ COMMITTED would read row versions and
  the "prevent" cases would not block (they would return the last committed value instead).
- Higher isolation means more blocking, lower concurrency and a greater chance of deadlocks (for example two
  SERIALIZABLE transactions that both read a range and then insert into it). Pick the lowest level that is correct.
- Scenarios are manual and timing-based by design (two windows); they are not automated tests.
- The phantom demo depends on `IX_Orders_Amount`; without it SERIALIZABLE still prevents phantoms but through
  coarser locks, so the lock output differs.
- Results on SQLite or other engines would differ; these scripts are SQL Server specific.
- `00_setup.sql` drops and recreates the two demo tables, but only in `ThinkschoolDay9`.
