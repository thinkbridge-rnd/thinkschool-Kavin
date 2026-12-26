# Production performance: warm replicas (26 Dec 2026)

## Problem
Both Container Apps ran with `minReplicas: 0`. After 5 min idle the first user hit a cold BFF and then a cold API
in sequence. The BFF upstream timeout (30 s) was shorter than the API cold start, and the browser retried 504 up to
three more times.

| Before (measured, cold) | Time |
|---|---|
| BFF `/health` | 44.4 s |
| BFF `/api/quotes`, API cold | 504 after 31.3 s, then 19.6 s on the retry |
| BFF `/api/quotes` (second sample) | 22.8 s |
| Warm path | 0.06-0.15 s |

(The SWA path `/api/quotes` returns 404 by design: production calls the BFF origin directly.)

## Changes
| Setting | Before | After | Where it is kept |
|---|---|---|---|
| API `minReplicas` | 0 | 1 | `infra/main.bicep` (`azd provision` no longer reverts it) |
| BFF `minReplicas` | 0 | 1 | `day17-azure.yml` deploy step passes `--min-replicas 1 --max-replicas 1` on every deploy |
| BFF upstream timeout | 30 s | 60 s | `appsettings.json` and `QuotesApi__TimeoutSeconds=60` env var on the app |
| API CPU/memory | 0.25 / 0.5 GiB | 0.5 / 1 GiB | `infra/main.bicep` (BFF stays 0.25 / 0.5 GiB) |
| Browser retry | 502, 503, 504, 0 | 502, 503, 0 | `retry.interceptor.ts` (a 504 already waited the full timeout) |

`maxReplicas` stays 1 because SQLite is a per-replica file in `/tmp`.
Managed Identity, JWT validation, ownership checks, CORS and the API contract are unchanged.

`az containerapp update --image ...` keeps scale settings, but a bicep or `azd` re-deploy of the BFF (which has no bicep
today) would reset them: keep `--min-replicas 1` in any new script.

## Round 2: first-request latency and CPU sizing (measured 26 Dec 2026)
Method: `evidence/perf/bench.mjs` (Node `https`, new connection per call, phase timings), 3 cold cycles each after 10 min idle with a
different first request per cycle, then 15 warm list, 5 warm sign-in and 5 warm health calls. Same script, same day, same apps.
Browser: `evidence/perf/browser-bench.mjs` (real Chrome, live SWA + BFF, fresh context per run). Server times are from Application Insights.

| Total ms (client) | API 0.25 vCPU / 0.5 GiB | API 0.5 vCPU / 1 GiB |
|---|---|---|
| Warm quote list p50 / p95 / max (n=15) | 56 / 328 / 336 | 51 / 102 / 103 |
| Warm sign-in p50 / p95 / max (n=5) | 1282 / 1501 / 1542 | 689 / 713 / 716 |
| Cold sign-in p50 / max (n=3) | 1804 / 2150 | 1274 / 1285 |
| Cold quote list p50 / max (n=4) | 248 / 598 | 216 / 1598 (see note) |
| Cold BFF health, first hit after idle | 173 | 47 |
| Cold direct API health, first hit after idle | 151 | 41 |
| API sign-in, server side (App Insights) | 1160-1335 | p50 618, max 1158 |
| Browser sign-in click to signed-in (n=5) | not measured | 657-760 |
| Browser `/quotes` list visible, first run after 20 min idle | not measured | 1982 (includes page load) |

Note: the 1598 ms cold list was the first authenticated call into a brand-new API process (App Insights: 879 ms server-side).
Earlier first calls after a new revision showed the same pattern (749, 793, 1624 ms). Idle time alone added nothing measurable in
6 cold cycles. The one unexplained 3.9 s first call seen at 08:41 (API side took 2 ms) did not recur. The deploy workflow now warms each new revision.
All 70 benchmark requests returned 200. Samples are small (3 cold cycles per config); they are indicative, not statistical proof.

Targets: first request under 2 s met (max 1.6 s); warm quotes under 500 ms met (p95 102 ms); sign-in under 2 s met at 0.5 vCPU
(cold max 1.29 s, browser 0.66-0.76 s) and borderline at 0.25 vCPU (cold p95 2.1 s). BCrypt work factor 12 is unchanged.

## Monthly cost estimate (Azure Retail Prices API, centralindia, 26 Dec 2026, idle rates 0.000003 USD per vCPU-s and GiB-s)
| Config | USD per month |
|---|---|
| Both apps 0.25 vCPU / 0.5 GiB (min 1) | about 11.7 before grant, about 10 after |
| **API 0.5 / 1 GiB + BFF 0.25 / 0.5 GiB (recommended)** | 11.7 (API) + 5.8 (BFF) = 17.5 before grant, **about 16 after** |
| Both apps 0.5 / 1 GiB | about 23.3 before grant (not justified: the BFF only forwards requests) |
Active traffic adds little (active vCPU 0.000024 USD/s). The free grant (180,000 vCPU-s, 360,000 GiB-s) is subtracted at about 1.6 USD.
Remaining trial credit cannot be read from the CLI: check Cost Management in the portal.

## Persistent database (options only, nothing migrated)
See `azure-sql-plan.md`. SQLite in `/tmp` is wiped on every revision or restart.
