# Day 9 Piece 2 — Reproduce and resolve a deadlock

## Objective

Reproduce a classic two-resource deadlock between two independent SQL Server sessions, capture the deadlock graph
with Extended Events, identify the victim, fix it with consistent lock ordering, and explain why the fix works.

## What was executed and what was not

| Item | Status |
|---|---|
| The deadlock reproduction, the Extended Events capture and the lock-ordering fix | **Run by hand by me** in two `sqlcmd` sessions against `thinkschool-sql`. All numbers below come from that run. |
| `deadlock-graph.xml` | The real file from that run, copied unchanged (`cmp` identical to the original). |
| The `.sql` scripts in this folder | **Written afterwards** from the manual steps. Before submission they were executed end-to-end (twice) from two persistent `sqlcmd` sessions plus a third connection, using the numbered sections of these exact files (see "Script verification run" below). |
| `deadlock-graph.xml` | Kept from my original manual run, unchanged. The verification run did not overwrite it. |

### Script verification run (audit, 2026-12-16)

Two cycles of reproduction + fix with `reset-data.sql` between them. Session SPIDs were 67 (A) and 68 (B).

| Check | Result |
|---|---|
| Reproduction | Msg 1205 raised in Session B in both cycles (victim Process ID 68); Session A committed |
| Blocking before the deadlock | SPID 67 blocked by 68, `LCK_M_X` |
| Balances after reproduction | 900.00 / 2100.00, total 3000.00 (both cycles) |
| Extended Events | 2 new `xml_deadlock_report` events; the graph parsed as XML: victim SPID 68, survivor SPID 67, both `X`, resource `ThinkschoolDay9.dbo.DeadlockAccounts` |
| Fix | no Msg 1205; B's first update waited on A (`LCK_M_X`), then resumed after A committed |
| Balances after fix | 1100.00 / 1900.00, total 3000.00 (both cycles) |
| Open transactions | 0 server-wide after each completed reproduction and each completed fix (checked after both sessions finished, not while a transaction was active); `@@TRANCOUNT` was 0 in both sessions at the start and end of each experiment |
| Other data | `dbo.Accounts` (2 rows, 3000.00) and `dbo.Orders` (3 rows, 550.00) unchanged |

Limits: this run used a throw-away runner that fed each numbered section to the two sessions; that runner is not in this
folder. The SPIDs differ from the historical 61/62 and 64/65, which is why the scripts never hard-code them.

## Prerequisites

- SQL Server 2022 in Docker (container `thinkschool-sql`), database `ThinkschoolDay9`, table `dbo.DeadlockAccounts`
  (`AccountId INT PRIMARY KEY`, `Balance DECIMAL(18,2) NOT NULL`).
- Two query windows (each is its own session) plus an optional third for `verify.sql` and `reset-data.sql`.
- Permission to read `system_health` (the built-in Extended Events session, already running).

## Files

| File | Purpose |
|---|---|
| `setup.sql` | Creates `dbo.DeadlockAccounts` if missing and loads 1 = 1000.00, 2 = 2000.00. Touches only that table. |
| `reset-data.sql` | Restores the starting data (5 s lock timeout, refuses to run inside an open transaction) |
| `repro-session-a.sql`, `repro-session-b.sql` | The deadlock, in numbered sections |
| `capture-deadlock.sql` | Reads the deadlock from `system_health` (`QUOTED_IDENTIFIER ON`) |
| `fix-session-a.sql`, `fix-session-b.sql` | The same work with consistent lock ordering |
| `verify.sql` | Balances, total, open transactions, blockers |
| `deadlock-graph.xml` | Actual deadlock graph from my run |

## Step-by-step reproduction

1. Run `setup.sql` (or `reset-data.sql` between experiments).
2. In window A run `A-0`, in window B run `B-0`. The two SPIDs must be different and open transactions must be 0.
3. Run in this exact order: **A-1** → **B-1** → **A-2** (blocks, leave it waiting) → **B-2** (deadlock) → **A-3** → **B-3**.
4. Run `capture-deadlock.sql` to read the graph and `verify.sql` to check the data.
5. `reset-data.sql`, then the fix: **A-1** → **B-1** (waits normally) → **A-2** → **B-2** (`fix-session-*.sql`), then `verify.sql`.

If a window hangs: Cancel it, run `IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;` in both windows, then `reset-data.sql`.

## Actual result of the reproduction (my manual run)

| | Session A (SPID 61) | Session B (SPID 62) |
|---|---|---|
| Priority | `DEADLOCK_PRIORITY NORMAL` | `DEADLOCK_PRIORITY LOW` |
| 1st statement | `UPDATE` Account 1, −100 (got the lock) | `UPDATE` Account 2, −200 (got the lock) |
| 2nd statement | `UPDATE` Account 2, +100 (waited for B) | `UPDATE` Account 1, +200 (waited for A) |
| Outcome | resumed and committed | chosen as the deadlock victim, rolled back |

Actual error in Session B:

```text
Msg 1205, Level 13, State 51.
Transaction (Process ID 62) was deadlocked on lock resources with another process and has been chosen as the
deadlock victim. Rerun the transaction.
```

Balances afterwards: Account 1 = 900.00, Account 2 = 2100.00, total = 3000.00 (only Session A's transfer applied).

## Actual Extended Events evidence

From `deadlock-graph.xml` (13,327 bytes, parsed as valid XML, source `system_health`, event `xml_deadlock_report`):

| Item | Value |
|---|---|
| Event time (UTC) | 2026-12-16 04:25:25.609 |
| Victim process | `processf0044aca8`, SPID 62 |
| Surviving process | `processf0044a8c8`, SPID 61 |
| Lock requested by both | `X` (exclusive) |
| SPID 62 waiting on key | `8194443284a0` |
| SPID 61 waiting on key | `61a06abd401c` |
| Resource | two key locks on `ThinkschoolDay9.dbo.DeadlockAccounts` (primary-key index) |

The file also contains the container ID as host name and the login name `sa`. It contains no passwords or tokens.
The historical SPIDs above are for this run only; the scripts do not hard-code them.

## Deadlock diagram

```mermaid
flowchart LR
    A["Session A (SPID 61)<br/>holds X on Account 1"] -- "waits for X on Account 2" --> K2(("Account 2<br/>key 8194443284a0"))
    B["Session B (SPID 62)<br/>holds X on Account 2"] -- "waits for X on Account 1" --> K1(("Account 1<br/>key 61a06abd401c"))
    K2 -. "held by" .-> B
    K1 -. "held by" .-> A
```

## Why it deadlocks (circular dependency)

A holds Account 1 and needs Account 2. B holds Account 2 and needs Account 1. Each waits for a lock the other will
never release, because neither can commit until it gets the second lock. Nothing can move forward, so SQL Server's
deadlock monitor breaks the cycle by killing one transaction. It chose B because B had the lower `DEADLOCK_PRIORITY`.

## The fix: consistent lock ordering

Both transactions now lock accounts in ascending `AccountId` order (1 then 2). B's first statement asks for Account 1,
which A holds, so B simply waits. A is never waiting for anything B holds, so the cycle cannot form. A commits, B
resumes and commits. This removes the circular dependency in this scenario. It does not remove every possible
deadlock (other tables, lock escalation, different access paths, or code that locks in another order can still
deadlock), so retry logic for error 1205 is still good practice.

### Actual result of the fix (my manual run, after resetting to 1000.00 / 2000.00)

The connections were reopened, so the new SPIDs were 64 (A) and 65 (B). Both used `DEADLOCK_PRIORITY NORMAL` and
`LOCK_TIMEOUT -1`.

| Check | Result |
|---|---|
| Error 1205 | none |
| B's first update | waited normally, then resumed by itself after A committed |
| Open transactions, SPID 64 / 65 | 0 / 0 |
| Account 1 / Account 2 | 1100.00 / 1900.00 |
| Accounts / total balance | 2 / 3000.00 |

## Before and after

| | Before (opposite order) | After (same order) |
|---|---|---|
| A locks | 1, then 2 | 1, then 2 |
| B locks | 2, then 1 | 1, then 2 |
| Result | deadlock, Msg 1205, B rolled back | B waits, both commit |
| Balances | 900.00 / 2100.00 (only A applied) | 1100.00 / 1900.00 (both applied) |
| Total | 3000.00 | 3000.00 |

## Blocking vs deadlocking

- **Blocking:** one session waits for a lock another holds. It ends when the holder commits or rolls back. This is
  normal. In the fix, B is blocked briefly by A.
- **Deadlock:** two or more sessions wait for each other in a circle. It never ends by itself, so SQL Server kills
  one victim and raises error 1205.

## Challenges I hit

- **Wrong SQL session:** I accidentally ran a command in the wrong session. I now check `@@SPID` and
  `@@TRANCOUNT` before each step. The scripts also have a guard that stops if the window already has an open
  transaction, so I do not change data by mistake.
- **`QUOTED_IDENTIFIER` was OFF** when I extracted the XML, so the XML methods failed. I added `SET QUOTED_IDENTIFIER ON`
  to `capture-deadlock.sql`.
- **Truncated XML in `sqlcmd`:** the graph was cut off because `sqlcmd` limits column width. I wrote the complete
  graph to a file instead (`deadlock-graph.xml`).
- **`-h` and `-y 0` together:** `sqlcmd` rejected these options as incompatible, so I removed one of them.
- **Reconnecting:** after reconnecting my sessions the SPIDs changed (61/62 became 64/65), so I checked the new SPIDs
  before running the fix.

## What I learned

I learned that a deadlock needs a circle: two sessions, two resources, opposite order. The fix is simple but needs
discipline: every piece of code must lock in the same order. I also learned that `system_health` already records
deadlocks, so I do not need to set up a trace in advance, and that a victim is chosen by priority first.

## What would break this

- Any code path that locks `DeadlockAccounts` in descending order brings the deadlock back.
- Running the sections in a different order, or in the wrong window, gives different results (no deadlock, or changes
  applied twice).
- Leaving a transaction open blocks the other session and `reset-data.sql` (it times out after 5 s).
- `system_health` is a rolling file, so old deadlocks eventually disappear; keep `deadlock-graph.xml`.
- With row-versioning isolation or other indexes, lock resources and timing differ.
- A real application should still retry after error 1205.

## AI assistance disclosure

I used Claude Code (Sonnet) to help write and document the scripts after I ran the experiment by hand, and to check
the XML and the read-only queries. The experiment, the evidence and the numbers are from my own run. I reviewed the
scripts, and the limitations above say exactly what was and was not re-executed.
