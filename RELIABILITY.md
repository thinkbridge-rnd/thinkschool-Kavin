# Reliability notes: database failure handling (Phase A)

Branch: `reliability-failure-handling`. Two kinds of evidence are used, and they are labelled where they appear:

- **Automated tests** in this repository (run locally; CI has not run this branch).
- **Manual local experiments** (Windows, .NET 10, Microsoft.Data.Sqlite 10.0.16, SQL Server 2022 in Docker). **The scripts and raw output were not kept in the repository, so these numbers cannot be reproduced from it.** Treat them as observations by the author, not as test evidence.

Nothing here was run against Azure, and Linux/Alpine behaviour at 0.25 vCPU was not measured.

## Current production setup (this is why R2 and R3 matter)
From `infra/main.bicep`: the container app runs **SQLite in `/tmp/quotes.db`** (line 247; ephemeral: lost on restart, redeploy and scale-to-zero), **one replica at most** (`maxReplicas: 1`, `minReplicas: 0`) and **0.25 vCPU** (line 211). The SQL Server provider exists and is tested, but production does not use it. If the template changes, this section must be re-checked.

## R4: confirmed transient database failures return 503

**Before:** every database exception except `DbUpdateConcurrencyException` became a generic HTTP 500 with the exception logged as an error, so an expected "database busy" looked like an application bug.

**After:** `DatabaseFailureClassifier` recognises only failures whose meaning was verified. `ExceptionMiddleware` maps them as below.

| Failure | Meaning | Response | Log |
|---|---|---|---|
| SQLite `SQLITE_BUSY` (5), direct or wrapped in `DbUpdateException` | The statement did not run; no row was written (manual experiment; `RealDatabaseLockTests` checks it for one INSERT). | 503 | Warning |
| SQL Server `1205` (deadlock victim) | SQL Server rolled back the victim's whole transaction (`@@TRANCOUNT` = 0; manual experiment). | 503 | Warning |
| SQL Server `-2` (command timeout) on GET/HEAD | A read changed nothing. | 503 | Warning |
| SQL Server `-2` on any other method | `-2` only says the client stopped waiting. It does **not** show whether a write committed, and it can also come from the read phase of a write endpoint. | **500** (unchanged) | Error, outcome unknown |
| Anything else (other SQLite codes, other `DbUpdateException`s, unexpected exceptions) | Not verified. | **500** (unchanged) | Error |
| Client cancellation | Not a database failure. | 499 (unchanged) | Information |

`SQLITE_LOCKED` (6) is deliberately **not** classified, because it was not verified. An existing mapping that matches first (400, 409) is never overridden, even if a busy error is in the exception chain.

**What is and is not established about `-2`.** Only command timeouts were exercised (real ones, in `SqlServerRealTimeoutTests`). A connection-open or pre-login timeout may also be reported as `-2`; that was not verified (one unreachable-host attempt gave error 258, not `-2`), and connection-pool exhaustion was not tested at all. The conservative direction is kept either way: on a write it stays 500, on a read it is a harmless 503. Only the first error's `Number` is checked. Other `SqlException` numbers, connection loss and Azure SQL transient codes are not classified.

### Retry-After and the endpoint marker
An error code describes one transaction, not a whole request. So `Retry-After: 5` is sent **only** when the 503 comes from an endpoint carrying `DatabaseRetrySafeMetadata`. Without the marker (the default), a 503 makes no retry promise. The server never retries a write itself.

`Retry-After` is **advice to the client, not a retry mechanism**, and it is a fixed 5 seconds with no jitter. Clients that act on it should:
- use a bounded number of attempts and add random jitter, so many clients do not return in the same second (synchronised retries can add load to an already busy database);
- retry only operations whose retry safety is established. The marker records that a retry after the *classified failure* cannot create a duplicate. It does not cover a lost response, a client timeout or a cancelled request, which is why `POST` endpoints can still produce duplicates (R3);
- never apply a generic "retry any 5xx" policy to non-idempotent writes. Generic client policies may retry a 503 even without `Retry-After`; that was already true for the previous HTTP 500.

The marker is on these 8 endpoints, each checked individually by reading the code (reads only, or exactly one `SaveChanges` and no other side effect; the authorization handlers do no I/O):

| Endpoint | Workflow |
|---|---|
| `GET /api/quotes`, `GET /api/quotes/{id}`, `GET /api/collections/{id}` | read only |
| `POST /api/quotes` | `QuoteCreationService` → one `SaveChanges` |
| `DELETE /api/quotes/{id}` | reads, then one `SaveChanges` (soft delete) |
| `POST /api/collections` | one `SaveChanges` |
| `POST /api/collections/{id}/items`, `DELETE /api/collections/{id}/items/{quoteId}` | reads, then one `SaveChanges` |

One `SaveChanges` does not by itself prove that every failure is safe to retry; the claim is limited to the three classified failures, where the transaction did not commit. It is **not** on `/api/auth/*`: refresh-token rotation commits in several steps and a retry can turn into reuse detection. A test fixes the allowlist to exactly these 8, so adding the marker anywhere else (or to a route group) fails the suite until reviewed.

The 503 body is generic ProblemDetails (no SQL, provider, path or error code). Provider and code go to the log and to the request trace (`quotes.db.failure.kind`, `quotes.db.failure.code`).

**What is logged with or without the exception.** The Warning for a confirmed transient failure omits the exception object: it is an expected condition and provider plus code are enough. The Error for an uncertain outcome includes the exception for diagnosis. A test checks that the logged text of a real SQL Server command timeout contains no SQL, no submitted value and no password. That check covers command timeouts only; other exception types were not inspected. Nothing from an exception reaches the client.

### Intentional contract changes
- Confirmed transient database failures: HTTP 500 → **503**. The log level of the middleware's own event changes from Error to **Warning**. That is the only event that changes:
  - Serilog request logging has no level override, so the request-completion event for a 503 is **still written at Error** (asserted by `InjectedBusy_LogsWarningWithExactCode_TagsTheTrace_AndRequestCompletionStaysError`).
  - EF Core's own command-failure event is also an Error and still appears (an existing logging test asserts that event, with parameter values redacted).
  - So an alert on Error-level logs will still fire for these failures. Alert on the rate of the middleware Warning, grouped by `DatabaseErrorCode`, to see a recurring deadlock or busy condition. Whether HTTP metrics exist depends on Azure Monitor being enabled; that was not verified.
- Successful responses, validation errors, authentication, authorization and ownership behaviour are unchanged.

## R2: SQLite contention and thread starvation (documented, not changed)

**Observations (manual local experiment; not reproducible from the repository):**
- SQLite's `ExecuteNonQueryAsync` is not asynchronous while waiting for a lock. The call blocked the calling thread for the whole wait (5,060 ms before it returned a task).
- The wait is the command timeout: 30 s by default, set with the connection string keyword `Default Timeout` (`Default Timeout=7` gave 7 s).
- Many blocked writers therefore hold many thread-pool threads. With 20 and 40 concurrent writers blocked behind a lock, `/health` missed 3 s probes for 1–2 seconds, then recovered once the pool grew. With 5 writers there was no stall.

**Why a shorter timeout is not a complete fix.** Measured once over 6,000 healthy concurrent POSTs per setting (no lock, one Windows machine, noisy latency; error counts were the more reliable signal; no repeat runs):

| Concurrent writers | `Default Timeout` 2 s | 5 s | 10 s | 30 s (default) |
|---|---|---|---|---|
| 8 | 25 errors | 0 | not run | 0 |
| 16 | 45 | 2 | 0 | 0 |
| 32 | 147 | 28 | 0 | 0 |
| 64 | not run | not run | 3 | 0 |

- A shorter timeout turns normal write queueing into errors.
- It did not remove the health stall (1–2 samples at every setting, because the threads are blocked at the same moment).
- Under starvation the timeout clock starts only when a thread picks the request up, so outcomes are partly decided by thread availability.

**Decision:** the default timeout is unchanged. No asynchronous writer gate was added. The durable fix is to run production on SQL Server (the provider and migrations already exist and are tested), whose driver waits asynchronously. Until then, thread starvation under write contention remains a live risk on the current production setup.

**What the automated tests do and do not show.** `RealDatabaseLockTests` holds a real write lock and shows a bounded wait, a 503 and recovery. Only one request is ever blocked there, so it says **nothing** about thread starvation, and it no longer asserts `/health` at all. No automated test shows that starvation is solved.

## R3: ghost writes and duplicate writes (documented, not fixed)

**Observed limitation (SQLite; manual local experiment, not reproducible from the repository).** The busy wait ignores the cancellation token:
- A request cancelled at 1 s while the lock was held for 6 s still waited until the timeout (5.06 s) and failed with BUSY, not `OperationCanceledException`.
- If the lock was released before the timeout (3 s), the insert **succeeded after the client had already cancelled**. At application level, a client that gave up at 4 s had its quote saved once the lock cleared.

**Consequence:** a client that abandons a request and retries can create a duplicate quote. A shorter timeout narrows this window but cannot close it (a lock that ends inside the window still produces the write).

**Not claimed:**
- Ghost writes are **not** eliminated by this change.
- SQL Server behaved differently in the experiment (cancelling at 1 s released the command and saved nothing), but SQL Server does **not** eliminate uncertain outcomes, lost responses or duplicate writes. A timeout, a dropped connection around commit, or a response lost on the way to the client still leaves the client not knowing whether the write happened, and a retry after any of those can duplicate it.
- Commit-phase failures were tested for one SQLite case only (see "What the commit-phase tests found").

**Idempotency keys (not implemented; a separate future improvement).** An `Idempotency-Key` header would remove duplicate creates, but it needs stored keys (a schema change), expiry and cleanup, and defined behaviour when a key is reused with a different body. It should be added only if real clients retry.

**No automatic write retries exist anywhere in this change.** `Retry-After` is advice to the client, given only for failures where the transaction did not commit, on endpoints checked for that.

## Tests (what each proves, and what it does not)
Names say what is proven. "Injected" tests send nothing to the database for the failing command, so they prove classification and the response, not rollback.

| Test | Proves | Does not prove |
|---|---|---|
| `DatabaseFailureClassifierTests`, `ExceptionMiddlewareDatabaseFailureTests` (unit) | Classification of direct and wrapped exceptions; marker present or absent; generic body; log level and structured `DatabaseErrorCode`/`DatabaseProvider`/`RetryAfterAdvised`; trace tags; 409 and 499 precedence | Anything about a database |
| `DatabaseFailureHandlingTests` (SQLite, `InjectedBusy_*`) | 503 + `Retry-After` on each of the 8 marked endpoints; none on login/refresh; recovery; 500 for unexpected and unclassified errors; 401 unchanged; Warning event, trace tags and the Error-level completion event; the marker allowlist and authorization guards | Rollback |
| `RealDatabaseLockTests` (SQLite) | A real `SQLITE_BUSY` after a bounded 1 s wait reaches the 503 path; the blocked write left no row; recovery after release | Thread starvation (one blocked request); commit-phase behaviour |
| `RealDatabaseLockTests` commit-phase pair (SQLite) | **WAL (the default EF Core creates):** an open reader does not block the commit; the write succeeds, so commit-phase lock contention is not reachable there. **Rollback-journal (test-only switch):** the INSERT is accepted, then fails with `SQLITE_BUSY` while it completes; the API returns 503 + `Retry-After`, the raw file has no row, no write lock is leaked, no late write appears after release, and the API recovers | That production would ever run in rollback-journal mode; any SQL Server commit-phase failure |
| `SqlServerDatabaseFailureTests` (`Injected*`, Docker) | Real `SqlException`s (1205, -2) map correctly; Error event for an uncertain outcome (no SQL, submitted text or password in the logged text); trace tags | Rollback; that the API's own transaction deadlocks |
| `BlockedRequestWatcherTests` (Docker) | The helper that waits for a real lock wait fails within its deadline, immediately if the request already finished, and propagates test cancellation | Anything about the API |
| `SqlServerRealTimeoutTests` (Docker) | The API's own command is seen waiting on a lock in `sys.dm_exec_requests`, then times out at the SqlClient command timeout (3 s): a read gives 503 + `Retry-After`; a write waiting for a lock gives 500 and **saves nothing** (checked after the lock is released); the service recovers | A timeout *during commit*; a deadlock raised by the API's own transaction |

The SQL Server test database had `is_read_committed_snapshot_on = 1` when checked (its origin was not determined). So a plain `SELECT` is not blocked by an exclusive lock there; the read test uses a schema-modification lock held in a rolled-back transaction. This is test-only: nothing persists.

### What the commit-phase tests found (SQLite)
- A single-INSERT `SaveChanges` (for example `POST /api/quotes`) uses **no explicit EF transaction**: it is one autocommit statement, so its commit is the statement's completion. The test proves the failure came *after* the provider accepted the INSERT (the command was recorded as executed, none as failed) and surfaced while the reader was completed.
- In the default WAL mode this could not be produced by lock contention. In rollback-journal mode (switched on only inside the test) it is `SQLITE_BUSY`, and the outcome supports the retry-safety claim for that case: no row, no leaked lock, no late write.
- EF Core also tries to set WAL when it opens a connection, so a database in another journal mode is converted on the next open (and fails with BUSY if a reader is active). Production was **not** inspected; it is assumed to be WAL because EF Core's migration creates the file.
- Multi-statement saves (the collection item endpoints) use an EF-owned transaction; a commit failure there was **not** tested. Source review of EF Core 10.0.16 and Microsoft.Data.Sqlite supports rollback of an incomplete transaction on dispose, but no test shows it.

## Remaining limitations
- No server-side retry, idempotency or writer gate (by decision).
- SQLite thread starvation and ghost writes remain on the current production setup (ephemeral SQLite in `/tmp`, one replica, 0.25 vCPU) until it moves to SQL Server, and SQL Server removes only part of the problem (see R3).
- Only the verified codes are classified; other transient errors (Azure SQL service-unavailable codes, connection loss, connection-open and pool-exhaustion timeouts) still return 500, except `-2` on a read, which returns 503.
- `-2` never shows whether a write committed.
- The manual experiments (R2/R3 numbers, rollback of `1205`) are not reproducible from the repository.
- Experiments ran on Windows; production is Alpine at 0.25 vCPU. Nothing was verified against Azure.
- Commit-phase failures: tested only for a single-INSERT autocommit on SQLite in a test-only journal mode (above). Not tested for multi-statement SQLite saves or any SQL Server commit. An API-owned SQL Server deadlock (a deadlock raised by the API's own transaction) is a documented follow-up; the deadlock tests use a real `SqlException` thrown from an interceptor.
- Refresh-token rotation (not marked) has its own limitation: if a rotation commits but the response is lost, a retry with the old token triggers reuse detection. Unchanged by this work.

## Rollback
After merge: `git revert <merge-or-commit-sha>`. Before commit, restore each modified file by exact path after reviewing `git diff <path>`, and delete the new files by exact path. No schema, package or infrastructure change is involved.
