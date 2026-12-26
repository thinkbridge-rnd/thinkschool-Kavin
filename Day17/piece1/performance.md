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
| Browser retry | 502, 503, 504, 0 | 502, 503, 0 | `retry.interceptor.ts` (a 504 already waited the full timeout) |

`maxReplicas` stays 1 because SQLite is a per-replica file in `/tmp`.
Managed Identity, JWT validation, ownership checks, CORS and the API contract are unchanged.

`az containerapp update --image ...` keeps scale settings, but a bicep or `azd` re-deploy of the BFF (which has no bicep
today) would reset them: keep `--min-replicas 1` in any new script.

## Monthly cost estimate (Azure Retail Prices API, centralindia, 26 Dec 2026)
Idle rates: vCPU 0.000003 USD/s, memory 0.000003 USD/GiB-s. Each app: 0.25 vCPU, 0.5 GiB, 30 days.
- vCPU: 0.25 x 2,592,000 s x 0.000003 = 1.94 USD; memory: 0.5 x 2,592,000 x 0.000003 = 3.89 USD; about 5.83 USD per app.
- Two apps: about 11.7 USD; minus the monthly free grant (180,000 vCPU-s, 360,000 GiB-s, valued at idle rates about 1.6 USD).
- **About 10 USD per month**, a little more with active traffic (active vCPU is 0.000024 USD/s). Requests are far below the 2M free grant.
- Not billed: ACR Basic and SWA Free are unchanged. Remaining trial credit is not readable from the CLI: check Cost Management in the portal.

## Persistent database (options only, nothing migrated)
SQLite in `/tmp` is wiped on every revision or restart, including this change. See deployment.md "Persistence".
Recommended next step, needing separate approval: Azure SQL Database free offer (the API already supports `Database:Provider=SqlServer`).
