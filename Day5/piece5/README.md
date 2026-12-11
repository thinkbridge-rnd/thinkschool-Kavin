# Day 5 Piece 5: Application Insights and KQL

> **Status: deployed and queried.** The live Quotes API on Azure Container Apps now exports its OpenTelemetry traces, metrics and logs to Application Insights. The required KQL query was run against genuine telemetry, the function `EndpointPerformance30m` is saved and verified, and the results are below. The mandatory portal screenshot is saved as `evidence/13-kql-query-result.png` (section 6.2).

## 1. Objective and result

| Requirement | Result | Evidence |
|---|---|---|
| Connect the deployed API to Application Insights through its existing OpenTelemetry instrumentation | Done. Same pipeline, no second SDK, no duplicate exporter (69 rows = 69 distinct request ids) | `03`, `05`, `09` |
| Run the exact KQL query against genuine telemetry | Done, 4 rows (section 6) | `07` |
| Save it as a reusable function `EndpointPerformance30m` | Done in the Log Analytics workspace, using the workspace schema (section 7) | `08` |
| Actual counts, p50 and p99 | Section 6 | `07` |
| One meaningful performance observation | Section 8 | `07`, `09`, `11` |

How to read the labels: **VERIFIED** = I ran it and the output is in `evidence/`; **INFERRED** = concluded from evidence; **UNVERIFIED** = not tested.

## 2. Architecture

```text
Quotes API (ASP.NET Core 10, one OpenTelemetry pipeline)
  |-- AddOpenTelemetryTracing: ASP.NET Core, EF Core, HttpClient spans; OTLP exporter only when
  |      OpenTelemetry:Otlp:Endpoint is set (local Jaeger; not set in Azure)
  |-- AddAzureMonitorExport -> UseAzureMonitor()  (traces, metrics, logs)
  v
Application Insights  appi-thinkschool-quotes   (workspace-based, IngestionMode LogAnalytics)
  v
Log Analytics workspace  log-thinkschool-quotes (PerGB2018, 30 days, 0.1 GB per day cap)
```

- **Connection string.** The existing Day 4 code could only read the connection string from Key Vault with a system-assigned identity. This deployment has no Key Vault and uses a user-assigned identity. So a second, explicit source was added: `ApplicationInsights:ConnectionStringSource` = `KeyVault` (the default, unchanged) or `Environment`. In `Environment` mode the app reads the standard `APPLICATIONINSIGHTS_CONNECTION_STRING`, checks it at startup, and never repeats it in an error. In Azure the variable is filled from the Container Apps secret `appinsights-connection-string` (a `secretRef`).
- **Sampling.** `ApplicationInsights__SamplingRatio=1` and no rate limit, so every request is exported. The cost control is the daily cap, not sampling.
- **Jaeger and local behavior preserved.** Azure Monitor is off unless `ApplicationInsights:Enabled` is true. Local development, tests and the Jaeger export are unchanged.
- **Reproducible.** `infra/main.bicep` creates the workspace and component and wires the secret and settings. The connection string is deliberately not a Bicep output (azd would store it in plain text); only the non-secret app id is output.

## 3. Files changed

| File | Change |
|---|---|
| `QuotesApi/Extensions/AzureMonitorExtensions.cs` | new `Environment` connection-string source; Key Vault path unchanged |
| `QuotesApi/Quotes.Tests.Integration/AzureMonitorTests.cs` | 7 new tests |
| `QuotesApi/appsettings.json` | documented default `ConnectionStringSource: KeyVault` |
| `infra/main.bicep` | workspace, Application Insights, secret, settings, `day5-piece5` tag on the two new resources |
| `Day5/piece5/` | this README and `evidence/` |

Tests: 684 before, **691 now** (226 unit, 29 domain, 417 integration, 19 SQL Server), 0 failed, local Release build with 0 warnings (`evidence/10`). The new tests check that the variable is used and Key Vault is never touched, that sampling passes through, and that a missing, malformed or unknown value stops startup without repeating the value. A targeted mutation (making the error message repeat the value) was caught by 2 of the 3 malformed-value tests, and the file was restored.

## 4. Deployment (ACTUAL)

The order matters: the image deployed before this piece does not know the new setting, and with Application Insights enabled it would fail at startup. So the new image was published first.

| Step | Command | Result | Evidence |
|---|---|---|---|
| 1 | `azd publish quotes-api -e quotes-api-day5` | exit 0, 14 s. Tag changed from the baseline `azd-deploy-1796982134` to `azd-deploy-1796987191` | `01` |
| 2 | `azd provision --preview` and ARM what-if | 2 creates, app modified, `thinkschool-env` ignored, no resource deleted or replaced. The registry and role-assignment "Modify" entries are the noise assessed in Piece 4 | `02` |
| 3 | `azd provision -e quotes-api-day5` | exit 0, 64 s | `03` |
| 4 | Verification | one active revision `quotes-api--0000001`, 100% traffic, `Healthy`; `/health` 200; unauthorized `POST` 401; probes, user-assigned identity, identity-based registry pull and min 0 / max 1 intact; the new variable is a `secretRef` | `04`, `05` |

One honest detail: the first health check right after provisioning returned curl code 000 (no connection) while the old revision was being deactivated. Three checks 25 seconds later returned 200, and only the new revision remained.

Resources created: `log-thinkschool-quotes` and `appi-thinkschool-quotes` (both tagged `assessment=day5-piece5`). Everything from Piece 4 is still present and unchanged in shape.

## 5. Controlled traffic (ACTUAL)

36 sequential requests, one per second, from 11:11:01Z to 11:11:44Z on 2026-12-11. No load test and no authentication endpoint touched (`evidence/06`):

| Requests | Status |
|---|---|
| 10 x `GET /health` | 200 |
| 20 x `GET /api/quotes` | 200 |
| 6 x `POST /api/quotes`, no token | 401 |

## 6. The required query and its actual results

Run unchanged in Application Insights `appi-thinkschool-quotes` at about 11:12:47Z (`evidence/07`):

```kusto
requests
| where timestamp > ago(30m)
| summarize count(), p50=percentile(duration, 50), p99=percentile(duration, 99) by name
| order by p99 desc
```

| name | count_ | p50 (ms) | p99 (ms) |
|---|---|---|---|
| GET /api/quotes/ | 20 | 2.304 | 1140.629 |
| GET /health | 36 | 0.706 | 102.394 |
| POST /api/quotes/ | 6 | 0.545 | 7.913 |
| GET / | 1 | 1.881 | 1.881 |

- The controlled requests are exactly 20, 6 and 10. `GET /health` has 36 because the Container Apps startup, liveness and readiness probes also call it; those are real requests and are counted.
- `GET /` (1 row, HTTP 404) is a request I did not send. It arrived at 11:10:47Z, before my traffic, and its origin is unknown. The app has no route for `/`. (The same kind of 404 appeared in the Piece 4 logs.)
- The request names carry a trailing slash (`GET /api/quotes/`); that is how the instrumentation reports the route.
- `cloud_RoleName` is `quotes-api` (the Container App name), not the `QuotesApi` set in code. Where the platform value comes from is INFERRED, not checked.
- Without the probes (`| where name != "GET /health"`, `evidence/09`) the rows are the same three endpoints with the same counts and percentiles.

### 6.2 Portal screenshot of the required query (second, later run)

![Required KQL query in the Application Insights Logs blade](evidence/13-kql-query-result.png)

The screenshot (`evidence/13`) shows the resource `appi-thinkschool-quotes`, the exact required query, and its result when run in the portal (query time 1 s 634 ms). Values as shown:

| name | count_ | p50 (ms) | p99 (ms) |
|---|---|---|---|
| GET /api/quotes/ | 2 | 59.9675 | 291.6527 |
| GET /health | 118 | 0.3101 | 4.5376 |

**Why this differs from section 6.** It is a different run of the same query over a different rolling 30-minute window; both are genuine. The portal run happened after the replica had scaled to zero and restarted, so the window no longer held the 11:11 burst. It holds only the 2 `GET /api/quotes` requests I sent after the cold start (291.7 ms and 60.0 ms, `evidence/11`) and probe traffic. The time of the portal run is not recorded in the screenshot, which shows no clock; the file was saved at 17:19 local time.

Read with the same caveats: 118 of the 120 rows are health probes. With only 2 samples the p99 (291.6527) is the slower request and the p50 (59.9675) is the faster one; they match the 291.653 ms and 59.968 ms recorded in `evidence/11` after rounding. The earlier results in section 6 are kept unchanged as the larger-sample record.

## 7. The saved function `EndpointPerformance30m`

Saved functions live in the Log Analytics workspace, where the same data is in the `AppRequests` table with `TimeGenerated`, `DurationMs` and `Name`. The required query uses the classic Application Insights schema, so it is run from the Application Insights resource (section 6) and was **not replaced**. The function is its workspace-schema equivalent:

```kusto
AppRequests
| where TimeGenerated > ago(30m)
| summarize count(), p50=percentile(DurationMs, 50), p99=percentile(DurationMs, 99) by Name
| order by p99 desc
```

Created with `az monitor log-analytics workspace saved-search create ... --category Functions --fa EndpointPerformance30m` (exit 0, `functionAlias=EndpointPerformance30m`, version 2).

**Verification (`evidence/08`).**
- Running `EndpointPerformance30m` in the workspace returns the same four endpoints as the required query.
- With identical fixed bounds on both sides (11:09:00Z to 11:13:00Z), the classic query in Application Insights and the `AppRequests` query in the workspace return **identical** counts, p50 and p99.
- The rolling `ago(30m)` runs differ only in `GET /health` (36, 40, 41) because probe requests kept arriving between the runs.
- The function is **not** resolvable from the Application Insights scope (HTTP 400, unknown name), so the function must be run from the workspace Logs blade.
- The function is not in Bicep. If it failed to save, it could have failed the whole provisioning after the app update, so it is a separate command. **UNVERIFIED:** whether the portal offers an Application Insights-scoped "Save as function" that behaves differently.

## 8. Performance observation

**Observation: the p99 of `GET /api/quotes/` (1,140.6 ms) is about 500 times its p50 (2.3 ms), and it is caused by warm-up of a fresh process, not by a slow endpoint. The much larger user-visible cost of a cold start, 52.8 s, does not appear in `requests.duration` at all.**

Evidence (`evidence/09`, `11`):
- Of the 20 `GET /api/quotes` requests, the first three in time order took 1,140.6, 478.5 and 78.0 ms and the fourth 2.5 ms; the slowest five overall were 1,140.6, 478.5, 78.0, 26.0 and 21.9 ms, and the other 15 were at most 21.9 ms. After the app restarted from zero replicas, the first two took 291.7 and 60.0 ms. The slow first calls fit warm-up of the code path and database access (JIT, first EF Core query); that cause is **INFERRED**, not measured.
- With only 20 samples, p99 is effectively the single slowest request, so it describes the first request, not the endpoint.
- After about 11 minutes with no traffic the replica was removed (scale to zero observed, `evidence/11`). The next request, measured by the client, took **52.8 s** (curl, one sample). In Application Insights every request in that window was 105 ms or less, because the platform start (replica, image pull, container start) happens before the app can record a request.
- Rejected requests are cheap: `POST /api/quotes` without a token has a p99 of 7.9 ms, consistent with the token being rejected before any heavy work (INFERRED, not traced).
- The `GET /health` p99 of 102.4 ms is a single request at 11:09:38Z, seconds after the process started; a first-request effect is the likely cause (INFERRED).

**What it means.** The p99 from `requests` understates what a user feels while scale-to-zero is on, and its high value here is a warm-up artifact of a very small sample. A fair latency view should exclude the first requests of each new replica or use more traffic, and cold-start time needs a client-side measurement or a platform metric. Keeping one replica running would remove the cold start at the cost of continuous compute; that is a decision, not something done here.

**Caveats.** All figures are single, small samples taken within minutes. Probe traffic is 36 of the 63 rows in the required result, so the unfiltered counts mostly describe probes. Cold start was measured once.

## 9. Cost and ingestion (list prices, USD; no zero-cost claim)

| Item | Figure |
|---|---|
| Log Analytics ingestion, Central India, PerGB2018 | 3.22 per GB (Azure Retail Prices API). A free allowance is also listed; its size is not shown and not verified |
| Hard ceiling | the 0.1 GB per day cap: at most about 0.32 per day. Reaching it silently drops the rest of the day's telemetry |
| Retention | 30 days, the minimum for this pricing tier, included in the ingestion price |
| Application Insights component | no separate charge (workspace-based) |
| Measured ingestion | about 292 KB billed from creation to 11:16:49Z (includes the 36-request burst); 268.5 KB in a 10-minute idle window with the replica running (`evidence/11`) |
| Extrapolation (INFERRED, crude) | a replica running all day at the idle rate would send about 0.037 GB per day (37% of the cap), roughly 0.12 per day at list price if no free allowance applied. With scale to zero it is lower |
| Unchanged | the Basic registry, about 0.1666 per day |

The remaining free-trial credit was not checked.

## 10. Exact Azure Portal steps for the mandatory screenshot

**Data freshness first.** The required query only looks at the last 30 minutes. My traffic was sent at 11:11 UTC, so its rows leave the window at about 11:41Z. If you capture later, send fresh requests first (a replica that has scaled to zero takes about 50 s to answer the first one):

```text
URI=$(azd env get-value SERVICE_QUOTES_API_URI -e quotes-api-day5)
for i in $(seq 1 10); do curl -s -o /dev/null $URI/health; sleep 1; done
for i in $(seq 1 20); do curl -s -o /dev/null $URI/api/quotes; sleep 1; done
for i in $(seq 1 6); do curl -s -o /dev/null -X POST $URI/api/quotes -H "Content-Type: application/json" -d '{"author":"a","text":"b"}'; sleep 1; done
```

Wait 1 to 3 minutes for ingestion (it took under a minute here).

**Screenshot 1: the required query (Application Insights).**
1. Sign in at https://portal.azure.com. In the top search box type `appi-thinkschool-quotes` and open it (resource group `thinkschool-rg`).
2. In the left menu open **Monitoring > Logs**.
3. Close the "Queries hub" pop-up with the X. If the editor shows "Simple mode", switch to **KQL mode** (top right).
4. Paste the query from section 6 exactly as written. Set the time range to **Set in query**, or Last 24 hours, so the picker does not conflict with the query's own `ago(30m)`.
5. Click **Run**. Capture the whole window so it shows the resource name `appi-thinkschool-quotes` in the scope, the query text, and the result grid with `name`, `count_`, `p50`, `p99`.

**Screenshot 2: the saved function (workspace).**
1. Search for `log-thinkschool-quotes` and open the Log Analytics workspace.
2. Open **Monitoring > Logs** and close the Queries hub.
3. In the left sidebar of the query editor, open the **Functions** tab and find `EndpointPerformance30m` (category Functions). Capture it showing in the list.
4. In the editor type `EndpointPerformance30m` and click **Run**. Capture the editor with the results grid.

Portal layouts change; the names and the scope shown in the top bar are what matter.

## 11. Security

- The connection string is an ingestion-only credential: it lets the holder send telemetry to this one component and read nothing. It is stored as a Container Apps secret, referenced by name, never printed here, not a Bicep output and not in any tracked file. It does pass through the ARM deployment, so deployment history can contain it.
- Local authentication stays enabled on the component, so anyone holding the key could send fake telemetry. Anyone with Contributor access to the app can read the Container Apps secret. This is the same accepted class of risk as the JWT secret in Piece 4.
- Workspace ingestion and query endpoints are public.
- Error messages for the new source never repeat the value (tested).
- Unchanged: authentication, the JWT secret reference, managed-identity registry pull, HTTPS-only ingress, Production mode, probes, and the region and resource-group guards.

## 12. Known limitations

- Application Insights was reached only after publishing the new image first; a provision with the old image would crash-loop.
- Probe traffic dominates `GET /health` counts; the required query is kept unchanged.
- Small samples: p99 is effectively the maximum.
- The daily cap stops telemetry for the rest of the day if reached.
- Cold start was measured once, by the client, and is not part of `requests.duration`.
- The origin of the single `GET /` request is unknown.
- Data in the ephemeral `/tmp` SQLite is lost on restart and scale-to-zero (Piece 4 limitation, unchanged).
- No alert is configured for this deployment (not required).
- The function is a separate command and not part of `azd provision`.
- Retention, the cap and sampling are settings for a training exercise, not production values.

## 13. What would break this

- Provisioning with an image that does not contain the `Environment` source (the app refuses to start).
- Deleting or rotating the component without updating the secret.
- Reaching the daily cap, or deleting the workspace (the saved function goes with it).
- Querying the function from the Application Insights scope instead of the workspace.

## 14. Evidence index (`evidence/`)

| File | Content |
|---|---|
| 01 | `azd publish` and the image tag change |
| 02 | Final preview and what-if |
| 03 | `azd provision` output |
| 04 | Resource verification (workspace cap, retention, component) |
| 05 | Application verification (health, 401, revision, settings by name, probes, identity) |
| 06 | The 36 controlled requests |
| 07 | The required KQL query and its actual results |
| 08 | The saved function, workspace equivalent, fixed-window comparison, scope check |
| 09 | Supporting queries (without probes, slowest requests, warm-up, duplicates, types) |
| 10 | Release build, 691 tests, mutation check, unchanged files |
| 11 | Scale to zero, cold start and ingestion volume |
| 12 | Secret scan |
| 13 | Portal screenshot of the required query (`13-kql-query-result.png`) |

Redaction: GUIDs (subscription, tenant and the role-assignment id) and the app's default domain are replaced with `<…-REDACTED>` and `<APP-DOMAIN>` markers. The connection string never appeared in any output.
