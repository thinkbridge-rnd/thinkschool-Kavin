# Day 18 Piece 1: Background jobs with a bounded Channel and a BackgroundService

## Objective
Move slow work out of the HTTP request. `POST /api/reports/quotes` answers `202 Accepted` with a job ID at once;
a background worker builds the report from the real database; `GET /api/reports/{jobId}` reads the result.
No new NuGet packages (no Hangfire). Angular, `infra/`, Azure workflows and the production database are untouched.

## Implementation summary
```
POST /api/reports/quotes  (can-edit-quotes)
  create job record (Queued) -> TryEnqueue
     queue full / closed  -> remove the record again, 503 + Retry-After
     accepted             -> 202 + Location + { jobId }
Bounded Channel<Guid> (capacity 100)  ->  ReportWorker : BackgroundService
     per job: new DI scope -> QuoteReportGenerator(QuoteDbContext) -> store result
GET /api/reports/{jobId}  -> owner only (404 for anyone else)
```

## Key source files (all new unless marked)
| File | Role |
|---|---|
| `QuotesApi/BackgroundJobs/ReportJobQueue.cs` | bounded channel, `TryEnqueue` never blocks |
| `QuotesApi/BackgroundJobs/ReportWorker.cs` | `BackgroundService`: scope per job, failure isolation, drain, forced stop |
| `QuotesApi/BackgroundJobs/InMemoryReportJobStore.cs` | job records (immutable snapshots, lock) |
| `QuotesApi/BackgroundJobs/QuoteReportGenerator.cs` | one `GROUP BY` query, soft-delete filter applies |
| `QuotesApi/BackgroundJobs/BackgroundJobOptions.cs` | capacity, job timeout, shutdown timeout, validated on start |
| `QuotesApi/Extensions/ReportEndpointExtensions.cs` | the two endpoints |
| `QuotesApi/Extensions/BackgroundJobExtensions.cs` | DI registration, sets `HostOptions.ShutdownTimeout` |
| `Program.cs`, `appsettings.json` (changed) | one `AddBackgroundJobs`, one `MapReportEndpoints`, a `BackgroundJobs` section |
| `Quotes.Tests.Integration/EndpointSecurityTests.cs` (changed) | the reviewed security matrix gets the new endpoint |

## Code samples (copied from the source)
Enqueue never blocks and says why it failed:
```csharp
    public EnqueueResult TryEnqueue(Guid jobId)
    {
        if (_channel.Writer.TryWrite(jobId))
            return EnqueueResult.Accepted;

        // TryWrite is false both when the queue is full and when it is completed.
        return _closed ? EnqueueResult.Closed : EnqueueResult.QueueFull;
    }
```
No orphan record when the queue rejects a job:
```csharp
        // Order matters: the record must exist before the worker can see the job ID.
        // If the queue then refuses the job, the record is removed again (no orphan).
        var job = store.Create(ownerId);
        var result = queue.TryEnqueue(job.Id);
        if (result != EnqueueResult.Accepted)
        {
            store.Remove(job.Id);
            http.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: result == EnqueueResult.QueueFull ? "The report queue is full." : "The service is shutting down.",
                detail: "The report was not queued. Try again later.");
        }
```
Graceful shutdown: close the queue, drain, and cancel only after the deadline:
```csharp
    public override async Task StopAsync(CancellationToken shutdownDeadline)
    {
        queue.Complete();

        if (ExecuteTask is null)
            return;

        try
        {
            await ExecuteTask.WaitAsync(shutdownDeadline);
        }
        catch (OperationCanceledException) when (shutdownDeadline.IsCancellationRequested)
        {
            logger.LogWarning("Shutdown deadline reached before the report queue drained. Cancelling remaining jobs.");
            await _forcedStop.CancelAsync();

            try
            {
                await ExecuteTask.WaitAsync(_options.ForcedStopGrace);
            }
            catch (TimeoutException)
            {
                logger.LogError("A report job did not react to cancellation within {Grace}.", _options.ForcedStopGrace);
            }
        }
    }
```
A new scope per job, and one bad job cannot stop the loop:
```csharp
        try
        {
            // A new scope per job: the DbContext lives for this job only and is then disposed.
            await using var scope = scopeFactory.CreateAsyncScope();
            var generator = scope.ServiceProvider.GetRequiredService<IQuoteReportGenerator>();
            var report = await generator.GenerateAsync(jobCts.Token);
            store.MarkSucceeded(jobId, report);
            logger.LogInformation("Report job {JobId} succeeded: {QuoteCount} quotes.", jobId, report.QuoteCount);
        }
        catch (OperationCanceledException) when (_forcedStop.IsCancellationRequested)
        {
            logger.LogWarning("Report job {JobId} was cancelled by shutdown.", jobId);
            store.MarkCancelled(jobId, ShutdownMessage);
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Report job {JobId} timed out after {Timeout}.", jobId, _options.JobTimeout);
            store.MarkFailed(jobId, TimedOutMessage);
        }
        catch (Exception ex)
        {
            // One bad job must never stop the loop. The details go to the log only; the
            // stored message is generic because exception text can hold sensitive data.
            logger.LogError(ex, "Report job {JobId} failed.", jobId);
            store.MarkFailed(jobId, FailedMessage);
        }
    }
```

## Architecture decisions
- **Bounded channel + `TryWrite`.** A full queue is a fast 503 with `Retry-After` (backpressure), not a blocked request thread and not unbounded memory.
- **Channel carries job IDs; the store holds the job.** The record is created *before* enqueue (so the worker always finds it) and removed if enqueue is rejected.
- **Scope per job.** The worker is a singleton; `QuoteDbContext` is scoped. `CreateAsyncScope()` per job avoids a captive DbContext.
- **Shutdown order.** `ExecuteAsync` ignores `stoppingToken` on purpose: `BackgroundService` cancels it the moment shutdown starts, which would kill the running job and make draining impossible. Work is cancelled only by `_forcedStop`, fired when the host's shutdown deadline (`HostOptions.ShutdownTimeout`, 30 s by default here) passes. After that the worker waits at most `ForcedStopGrace` (5 s) so a job that ignores cancellation cannot block exit.
- **Time-boxed jobs.** Each job runs under a linked token with `JobTimeout` (2 min). A timeout is `Failed`; a shutdown is `Cancelled`.
- **Errors.** The stored error is generic; exception details go to the log only.
- **Ownership.** The owner key comes from validated claims (`IOwnerResolver`). A job is visible only to its owner; others get 404, not 403, so the ID's existence is not revealed.
- **Authorization.** Same policy as other writes (`can-edit-quotes`). The report covers all non-deleted quotes; quotes are already publicly readable (`GET /api/quotes`), so it reveals nothing new.

## BackgroundService vs IHostedService vs Hangfire
| | `IHostedService` | `BackgroundService` | Hangfire |
|---|---|---|---|
| What it is | The interface: `StartAsync` / `StopAsync` | An abstract class that implements it; you write one `ExecuteAsync` loop | A library with storage, dashboard, retries, schedules |
| You write | Start, stop and the task plumbing yourself | Only the loop (this piece also overrides `StopAsync` for the drain) | Job methods; Hangfire runs them |
| Survives restart / many replicas | No | No (queue is in memory) | Yes (jobs are in SQL Server etc.) |
| Retries, scheduling, UI | No | No | Yes |
| Cost | none | none | new dependency, storage, ops |

Use `IHostedService` for a custom lifecycle, `BackgroundService` for a simple in-process loop (this piece), and Hangfire when jobs must survive restarts, run on several replicas, retry, or be scheduled.

## Tests (new)
- **Unit, 25** (`Quotes.Tests.Unit/BackgroundJobs`): queue order, capacity, closed, drain-after-complete; store transitions and "a finished job is never overwritten"; worker: processes a job, scope per job and disposed, failure isolation with a generic error, timeout, removed-record skip, **drain before cancel**, **deadline expiry cancels running and queued jobs**, a job that ignores cancellation cannot hang shutdown. No sleeps for ordering: a `TaskCompletionSource` and a `CancellationTokenSource` that the test fires.
- **Integration, 12** (`Quotes.Tests.Integration/ReportJobTests.cs`): 401, 403, 202 + Location, real DB report (soft-deleted excluded), request returns while the job is still running, owner isolation (Entra A vs B), 404 unknown, **queue full gives 503 and leaves no orphan record**, failure isolation over HTTP, **real host stop drains queued jobs and refuses new ones**, **real host stop with an expired deadline cancels running and queued jobs**.
- `EndpointSecurityTests` matrix updated with `POST /api/reports/quotes => can-edit-quotes` (that test fails if an endpoint is not listed).

### Targeted mutation checks (local)
| Mutation | Result |
|---|---|
| delete `store.Remove(job.Id)` after a rejected enqueue | `PostReport_QueueFull_...LeavesNoOrphanRecord` failed |
| remove the owner comparison in `GetReport` | `GetReport_AnotherUsersJob_Returns404...` failed |
| cancel running work at the start of `StopAsync` (no drain) | `StopAsync_JobsStillQueued_DrainsAllOfThemBeforeStopping` failed |

All three files were restored byte-for-byte afterwards.

## Test results (local, Release, 2026-12-28)
Expected total after this piece: 29 + 370 + 549 + 54 = **1,002**. Baseline was 29 + 345 + 537 + 54 = 965 (+25 unit, +12 integration).

| Suite | Baseline | Final |
|---|---|---|
| Tests.Domain | 29 passed | 29 passed (1 s) |
| Quotes.Tests.Unit | 345 passed (15 s) | **370 passed** (14-15 s) |
| Quotes.Tests.Integration | 537 passed (35 s) | **549 passed** on 4 of 8 full runs (44-48 s); the other 4 runs were 548 passed + 1 failed, always the same pre-existing flaky test (below) |
| Quotes.Tests.SqlServer | 54 failed first (Docker down), then **54 passed** on rerun (1 m 17 s) | **54 passed, 90.9 s, run manually by Kavin** after the change (user-reported). Not reproduced in my session, see below |
| Build | 0 warnings, 0 errors | 0 warnings, 0 errors |

### GitHub CI result (CI, not local)
| | |
|---|---|
| Run | [52226974787](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/52226974787), workflow `CI`, event `push` |
| Verified commit | `8ad7b336eee1fd63da00cb18d138b5198e80fff7` on `day18-piece1-background-jobs` |
| Result | **success**, about 3 minutes (2026-12-28 04:49:37Z to 04:52:28Z) |
| Jobs | Build and test (.NET 10, Release): success; SQL Server 2022 integration tests (Testcontainers): success; Coverage gate (QuotesApi line coverage): success. 0 failed steps. |
| Tests | **1,002 passed, 0 failed, 0 skipped**: Domain 29 (1 s), Unit 370 (14 s), Integration 549 (36 s), SQL Server 54 (1 m 3 s) |
| Deployment | None. Only `CI` ran; no Azure or deploy workflow was triggered by the branch push. |

This run also independently confirms the SQL Server suite (54/54) that could not be reproduced in my local session (see the notes below). The flaky test named below passed in this run.

**Honest notes**
- **Local session (kept for the record).** No single local run produced 1,002 passes. Domain 29, Unit 370 and Integration 549 were each observed passing (Integration on clean runs). SQL Server's 54 passed in Kavin's own run; in my session Docker Desktop's engine returned HTTP 500 and the SQL Server container exited with code 255, so I could not repeat it. The 1,002 total therefore combines my runs with that one user-reported run.
- **Flaky test, not part of this change.** `RealNetworkResilienceTests.CallerCancellation_StopsTheRealRequest_WithoutRetryOrCircuitFailure` (a real-loopback timing test) failed in about half of my Integration runs, and in 7 of 8 isolated runs on the unmodified Day 17 / `main` code (`0bf216b`). It passed in the baseline run. I did not change it. Its failure rate should be looked at separately.
- One early run also failed `EndpointSecurityTests` because the new endpoint was not yet in the reviewed security matrix. That was a genuine consequence of my change and is fixed .
- Disposable containers: four stale Testcontainers containers from my own failed runs (labelled `org.testcontainers=true`, created at the times of my runs, none running, no published ports) were removed by name. No other container was touched.

## Self-review (security, DI, cancellation, graceful shutdown)
| Area | Result |
|---|---|
| Authentication / authorization | Both endpoints sit in one group with `RequireAuthorization(can-edit-quotes)`; anonymous gets 401, a token without the permission gets 403 (tests). The security matrix test lists the new endpoint. |
| Ownership | Owner comes from validated claims via `IOwnerResolver`; never from the request. Other users get 404 (no existence leak). Job IDs are random GUIDs, but the owner check does not rely on that. |
| Data exposure | The report covers non-deleted quotes only (query filter); quotes are public via `GET /api/quotes`, so nothing new is exposed. Errors are generic; exception text goes to the log only. |
| DI | Worker, queue, store are singletons. The generator and `QuoteDbContext` are scoped and resolved from `CreateAsyncScope()` per job, disposed after the job (test). Options validated on start. |
| Cancellation | The HTTP request token is deliberately **not** passed to the job (a client disconnect must not cancel the report). The job uses a token linked to the forced-stop source plus `JobTimeout`; that token reaches `ToListAsync`. Timeout and shutdown are told apart (`Failed` vs `Cancelled`). |
| Graceful shutdown | Queue closed first, then drain, then cancel only at the host deadline, then a bounded grace wait. Tested in unit tests (deterministic, no sleeps) and on the real host. |
| Remaining risk (Medium) | Any holder of `can-edit-quotes` can fill the shared queue (others then get 503) and grow the in-memory store. There is no per-user limit or retention. Accepted for Day 18 and listed under limitations. |
| Remaining risk (Low) | A job that ignores cancellation is abandoned after `ForcedStopGrace` and stays `Running`. |
No Critical or High findings.

## Pre-push verification (read-only, nothing pushed)
- **Remote and organization:** `origin` = `https://github.com/thinkbridge-rnd/thinkschool-Kavin.git` (`thinkbridge-rnd`).
- **Base:** branch is exactly 1 commit ahead of `origin/main` (`17371ec`), merge-base equals `origin/main`. The old `QuotesApi/` layout is kept; the unfinished `Backend/` restructure in the organized worktree is not part of this branch.
- **Changed files (21):** 6 under `Day18/piece1/` (README, 3 evidence files, 2 scripts); 8 new production files (`QuotesApi/BackgroundJobs/*` x6, `Extensions/BackgroundJobExtensions.cs`, `Extensions/ReportEndpointExtensions.cs`); 3 edited existing files (`Program.cs` +2 lines, `appsettings.json` +6 lines, `EndpointSecurityTests.cs` +3/-1); 4 new test files.
- **Not touched:** `.github/`, `infra/`, `azure.yaml`, migrations, `Data/`, Angular, `Backend/`, `Frontend/`, other Day folders. No new NuGet package. No database, connection string or auth configuration changed (`appsettings.json` only gains a `BackgroundJobs` section).
- **Secrets:** a scan of the added files found no tokens, keys or passwords. The scripts create random secrets at run time and delete them; the evidence files print no tokens. No `*.db` or TRX files are committed.
- **GitHub Actions triggers:**
  - `ci.yml`: runs on a push to **any** branch (build and tests only, no deploy, no Azure login). Pushing this branch will start CI, including the Docker-based SQL Server job.
  - `day17-azure.yml`: push trigger is `main` only, and its `deploy` job additionally requires `github.ref == refs/heads/main` and a non-PR event. A push of `day18-piece1-background-jobs` does **not** deploy. Its `pull_request` trigger does not list `QuotesApi/**`, so a PR would not run this workflow either.
  - `day1-piece5.yml` and `day13-angular.yml` are path-filtered to `Day1/piece5/**` and `Day13/piece1/quotes-ui/**`; this branch touches neither.
  - **Important:** merging this branch into `main` would match `QuotesApi/**` in the `day17-azure.yml` push trigger and **deploy the new API to production**. The deploy is gated by the `production` environment, but that is a merge-time decision to make deliberately.

## Real API evidence (local, throwaway SQLite, own port, random secrets)
Scripts: `scripts/run-evidence.ps1`, `scripts/run-shutdown-evidence.ps1`. Output: `evidence/real-api-run.txt`, `evidence/real-shutdown-run.txt`.
- `POST /api/reports/quotes` without a token: **401**. With a token: **202 in 11 ms**, `Location: /api/reports/{id}`, status `Queued`.
- `GET` shows `Succeeded` with `authorCount 2`, `quoteCount 3`: four quotes were created and one soft-deleted, so the deleted one is correctly excluded.
- Unknown job ID: **404**.
- Burst of 300 concurrent POSTs at `QueueCapacity=1`: **296 x 202, 4 x 503** with `Retry-After: 5`. The log shows 297 successful jobs (296 + the earlier one): no accepted job was lost and no rejected job left a record.
- Real **Ctrl+C** on a real API process with 1500 jobs queued: the process exited cleanly, the log shows `Application is shutting down...`, **1500 of 1500 jobs succeeded, 0 cancelled**. Real reports take a few milliseconds, so the worker had already finished everything before the signal; **this run does not prove the drain by itself**. The drain and the deadline are proven deterministically by the unit tests and the two real-host integration tests above.
- Failure isolation with a real failing job cannot be forced without changing production code, so it is proven by the unit and integration tests (a generator that throws), not by a real-process run.

## Verification commands
```powershell
dotnet build QuotesApi.slnx --configuration Release
dotnet test QuotesApi.slnx --configuration Release --no-build --blame-hang-timeout 5m --blame-hang-dump-type none
pwsh Day18/piece1/scripts/run-evidence.ps1
pwsh Day18/piece1/scripts/run-shutdown-evidence.ps1
```

## Known limitations (on purpose, to keep Day 18 simple)
- **Unbounded job-store growth.** Nothing deletes finished jobs; each report holds one row per author. Fix: a retention sweep (for example removing jobs older than 1 hour) or a persistent store with a TTL.
- **Restart data loss.** Queue and store are in memory. A deploy or crash loses queued and finished jobs; a client then sees 404 for a job that existed.
- **Multi-replica.** Each replica has its own queue and store. Today the API Container App is pinned to a single replica (`minReplicas: 1`, `maxReplicas: 1` in `infra/main.bicep`), so this is safe as deployed. If `maxReplicas` is ever raised, `GET` can reach a replica that never saw the job (404), and the 503 and the drain are also per replica. A shared store and queue (database, Azure Storage Queue, Service Bus) or Hangfire is needed.
- **Shutdown depends on the platform grace period.** `ShutdownTimeout` (30 s) must not exceed the host's termination grace period, or the platform kills the process first. Container Apps was not changed.
- One worker, one job at a time. Capacity 100 is a default, not a measured number.
- A job that ignores cancellation is abandoned after `ForcedStopGrace`, and its record stays `Running`.

## What I learned
- `BackgroundService` cancels `stoppingToken` as soon as shutdown starts, so a graceful drain needs its own cancellation source, fired only at the deadline.
- `TryWrite` on a bounded channel is the honest way to apply backpressure from an HTTP handler.
- A singleton cannot hold a scoped `DbContext`; make a scope per unit of work.
- Create the record before enqueue and delete it on rejection, so the worker never races the endpoint and failures leave no trace.

## What would break this
- Replacing `TryEnqueue` with `await WriteAsync` (blocks requests when full).
- Passing `stoppingToken` to the job (shutdown cancels it at once, no drain).
- Resolving `QuoteDbContext` in the worker constructor (captive dependency).
- Running more than one replica without a shared store.
- A platform grace period shorter than `ShutdownTimeout`.
