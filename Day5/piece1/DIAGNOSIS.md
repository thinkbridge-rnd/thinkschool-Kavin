# Diagnosis: slow `GET /api/quotes`

## Diagnosis note (94 words)

GET /api/quotes?page=1&size=50 took a median 23.5 ms server-side (max 35.3 ms). The Jaeger trace showed 52 spans: the request plus 51 EF Core database spans, one ID query and 50 per-row SELECTs. No single span was slow (median longest 0.40 ms); the cost was the cumulative round trips, about 11.6 ms of database time plus per-query overhead. The cause was QuoteRepository.GetAllAsync, whose loop called GetByIdAsync for every ID. Replacing it with one ordered, paged, AsNoTracking query left 2 spans and a 2.2 ms median. Trade-off: the whole page is read in one result set.

All numbers come from `evidence/before-analysis.txt` and `evidence/after-analysis.txt` (local run, SQLite, 15 measured requests each).

## What the trace showed

- Trace `4ac1ca086571d14554e2a7ce999b5942` (before-fix, the median request): root span `GET /api/quotes/` with 51 child spans named `main` (the SQLite database name, the EF instrumentation default).
- The first child is `SELECT "q"."Id" ... LIMIT @p1 OFFSET @p`. The other 50 are `SELECT ... WHERE "Id" = @id`, executed one after another.
- Serilog independently logged 51 `Executed DbCommand` events for each of the 18 traces, so the count of 51 is not an artifact of the exporter.
- Slowdown pattern: cumulative repeated spans, not one slow span. The longest span had a median of 0.40 ms. About half of the request time (11.6 of 23.5 ms median) is inside database spans. The rest is the gaps between spans: EF per-query overhead, connection handling and serialization.

## Root cause and layer

Repository layer, `QuoteRepository.GetAllAsync`. The experiment commit read the page's IDs in one query and then called `GetByIdAsync` inside a `foreach`, one round trip per row. This was an **intentionally introduced** regression for the assessment. It was never in `main` or in production.

## Fix and trade-offs

One query with `AsNoTracking`, `OrderBy(Id)`, `Skip`, `Take` and the global soft-delete filter, passing the cancellation token. It is the shape `main` already had.

- Projection or `Include` were not needed: `Quote` has no related entities to load.
- A batched `Where(q => ids.Contains(q.Id))` would still be two round trips and gives no ordering guarantee without `OrderBy`.
- Trade-off: one result set holds the whole page (max 100 rows). That is bounded by the existing `size <= 100` validation.
- Absolute times here are small because SQLite runs in-process. Against a networked database each avoided round trip would save much more. That is expected, not measured.

## Why Jaeger showed "Incomplete" on the before-fix trace

**Hypothesis:** the client-generated `traceparent` header points at a parent span that is never exported, so Jaeger sees a span whose parent is missing.

**Verified with the trace data (not the UI):**

- Before-fix trace `4ac1ca086571d14554e2a7ce999b5942`: the root span `GET /api/quotes/` has `parentSpanId = 857d183814db9590`. That ID is not any span in the trace (52 spans, 1 orphan: the root itself).
- In the before-fix run all 18 traces, and in the after-fix run all 18 traces sent with `traceparent`, have a root `parentSpanId` that is absent from the trace (`parentInTrace=False`).
- After-fix control request, sent **without** a `traceparent`: trace `ea665158b36037d225af6c3cf7aa6d09` has an empty root `parentSpanId`. It is a true root, so nothing refers to a missing span.

**Cause:** my experiment script generated a random parent span ID for each request and never exported a span with that ID. This is a harness artifact, not an application defect. Trace propagation itself worked: the server continued the client's trace ID.

**UI confirmation:** the after-fix median screenshot (`evidence/after-fix-median-trace.png`) shows the Jaeger warning `parent span ID=6638dfc1fbc09918 is not in the trace; skipping clock skew adjustment`. That ID is the `rootParent` recorded for measured run 6. The control screenshot (`evidence/after-fix-trace.png`) shows no warning.
