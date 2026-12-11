# Day 5 Piece 1: Diagnose a slow endpoint using traces

## Objective

Reproduce a performance problem, diagnose it from real distributed traces, fix it, and verify the improvement with the same experiment.

## Implementation summary

- The existing OpenTelemetry setup (ASP.NET Core and EF Core instrumentation, OTLP to a local Jaeger) was reused. No application observability code changed.
- A **controlled N+1** was introduced into `QuoteRepository.GetAllAsync` (`GET /api/quotes`): one query for the page's IDs, then one query per ID. It was run only on a local database.
- The before-fix trace was captured, the cause diagnosed, then the query was restored to a single one.
- A database command-count regression test was added. It does not depend on timing.

> The N+1 was an **intentionally introduced performance regression**. It was never in `main` or in production, and it is **not** in this branch's history.

## Commits

| Role | Hash | Where |
|---|---|---|
| Base (`main`, Day 4 Piece 7 merged) | `a8c8ad5` | remote |
| Experiment: introduce N+1 | `f0b46ed` | evidence-only branch `day5-experiment-n-plus-1` (**never merge**) |
| Regression test (on the evidence branch) | `c934416` | `day5-experiment-n-plus-1` |
| Fix: single query | `c9f4828` | `day5-experiment-n-plus-1` |
| Regression test (this PR branch) | `5dfb58c` | `day5-observability-diagnosis`, cherry-picked onto `a8c8ad5` |

`main` already contained the single-query form, so the fix commit `c9f4828` restores it and this PR branch needs no production change. This branch carries only the test infrastructure, the test and these documents. The experiment and fix commits are on the separate branch `day5-experiment-n-plus-1`, pushed as evidence only. The experiment commit is not in this branch's history and must not reach `main`.

## Key source files

- `QuotesApi/Repositories/QuoteRepository.cs`: `GetAllAsync` (unchanged versus `main`).
- `QuotesApi/Quotes.Tests.Integration/DatabaseCommandCounter.cs`: counts EF commands (text only, no parameter values).
- `QuotesApi/Quotes.Tests.Integration/QuoteListQueryCountTests.cs`: the regression test.
- `QuotesApi/Quotes.Tests.Integration/QuotesApiFactory.cs`: registers the counter interceptor.

## Before and after

Same endpoint (`GET /api/quotes?page=1&size=50`), same provider (SQLite), same 50 synthetic quotes, same build configuration (Release), same procedure: 3 warm-ups, then 15 measured requests. Separate fresh database and app process for each run. Local machine, public endpoint (no token sent). Source: `evidence/*-analysis.txt`.

| Metric (15 measured requests) | Before | After |
|---|---|---|
| HTTP status | 200 ×15 | 200 ×15 |
| Items returned | 50 | 50 |
| Database commands per request | **51** (Jaeger spans and Serilog agree) | **1** |
| Spans per trace | 52 | 2 |
| Server request span, median / max | 23.47 / 35.30 ms | 2.24 / 2.87 ms |
| Client request time (curl), median / max | 25.4 / 37.1 ms | 5.1 / 5.7 ms |
| Sum of database spans, median | 11.55 ms | 0.59 ms |
| Longest single database span, median | 0.40 ms | 0.59 ms |

- Server request span: about 10.5 times faster at the median. Client time: about 5 times faster, because curl process time stays.
- **Before:** the slowness was cumulative, from 51 small spans. The 13.26 ms maximum single span was one outlier request. It is not the pattern.
- Absolute times are small because SQLite is in-process on localhost. The reduction in round trips is the result. I do not claim the same factor for a networked database.
- The before and after runs were not interleaved. Single-machine noise applies. For example, the first after-fix warm-up request took 9.0 ms client-side.

Trace IDs:

- Before-fix, median request: `4ac1ca086571d14554e2a7ce999b5942`
- After-fix, same procedure, median server time: `858e2548ca5ad71be3b103c6d7e0268a`
- After-fix control (no `traceparent`, a clean root): `ea665158b36037d225af6c3cf7aa6d09`

## Screenshots

Captured by Kavin from the local Jaeger UI (http://localhost:16686, service `QuotesApi`, operation `GET /api/quotes/`). I checked each file against the measured data.

| File | Shows |
|---|---|
| [before-fix-initial-query.png](evidence/before-fix-initial-query.png) | Trace `4ac1ca08…`: 52 spans, 23.5 ms. Root plus 51 database spans. The first span is the ID query (`SELECT "q"."Id" … LIMIT @p1 OFFSET @p`, 400 µs). The "Incomplete" badge is visible. |
| [before-fix-database-span.png](evidence/before-fix-database-span.png) | Same trace. The second span is the per-row query (`SELECT "q"."Id", "q"."Author", … WHERE NOT ("q"."IsDeleted") A…`, 242 µs), repeated 50 times. |
| [after-fix-median-trace.png](evidence/after-fix-median-trace.png) | Trace `858e2548…`: 2 spans, 2.2 ms, with the complete single SQL statement. It also shows the warning `parent span ID=6638dfc1fbc09918 is not in the trace`. The ID matches `rootParent` of measured run 6 in `evidence/after-analysis.txt`. |
| [after-fix-trace.png](evidence/after-fix-trace.png) | Control trace `ea665158…` (no `traceparent`): 2 spans, 1.6 ms, no "Incomplete" warning. |

The two before-fix screenshots show the same span list with a different span expanded.

## Tests (local, Release)

- Build: 0 warnings, 0 errors.
- Total: **678 passed, 0 failed** (baseline 674 plus 4 new).

| Project | Passed |
|---|---|
| Tests.Domain | 29 |
| Quotes.Tests.Unit | 226 |
| Quotes.Tests.Integration | 404 (was 400) |
| Quotes.Tests.SqlServer | 19 (needs Docker) |

- Mutation check: the 4 new tests **fail** against the experiment code (`f0b46ed`: 2, 6 and 11 commands for page sizes 1, 5 and 10; expected 1) and pass against the single query.
- GitHub CI has not run on this branch. Everything above is local.

## Reproduction

```bash
# 1. Jaeger (pinned image, localhost only)
docker run -d --name quotesapi-jaeger \
  -p 127.0.0.1:16686:16686 -p 127.0.0.1:4317:4317 -p 127.0.0.1:4318:4318 \
  jaegertracing/jaeger:2.23.0@sha256:3823829974ccfc2485d2e48b165579091f32295022ae80ca49704e2f4834116e

# 2. Build, then run the experiment against any commit
dotnet build QuotesApi.slnx -c Release
EXPERIMENT_DIR=/path/to/empty/scratch/dir bash Day5/piece1/scripts/run-experiment.sh before
python -I Day5/piece1/scripts/analyze_traces.py <results.tsv> <app.log> > analysis.txt
```

- The script creates a fresh uniquely named SQLite file, random JWT key and seed password (kept in memory, never written to disk), seeds 50 quotes through the API, then measures.
- To see the "before" numbers, check out `f0b46ed`, rebuild and rerun.
- The checked-in script differs from the one I executed only in the `BASE` and `APP_DIR` lines (paths).

## Known limitations

- Single machine, SQLite only. Not repeated on SQL Server.
- `GET /api/quotes` is public, so authentication and authorization were not part of this experiment. They are covered by existing tests.
- The KQL queries (`KQL.md`) were not executed against Azure.
- The "Incomplete" warning comes from the experiment script's made-up parent span ID, not from the application (see `DIAGNOSIS.md`).
- The experiment and fix commits are on the evidence-only branch `day5-experiment-n-plus-1`, not in this PR. The experiment commit's message still says "local only" because it was written before the branch was pushed.

## What I learned

- A trace shows the shape of a problem. Fifty-one equal, tiny spans under one request is an N+1, even when no single span is slow.
- Count database commands, not milliseconds, in a regression test. A count is deterministic. A timing threshold is flaky.
- A test is only trusted once it has failed on the bug. Mine failed with 2, 6 and 11 commands.
- Making up a `traceparent` in a test client creates an orphan parent, which Jaeger flags as incomplete. The warning came from my harness, not the app.

## What would break this

- A new `Include`, a lazy-loading proxy or a per-row lookup in a mapper would raise the command count. The test fails if it exceeds 1.
- Adding another legitimate query to `GET /api/quotes`, such as a total count, would also fail the test. Update it on purpose.
- Replacing SQLite with another provider changes the `LIMIT` text assertion. The count assertion still holds.
- If the OTLP endpoint is unset or Jaeger is down, no spans are exported. The Serilog command log is then the only cross-check.
