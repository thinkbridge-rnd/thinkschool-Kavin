# Application Insights check — query and captured results

Read-only. Run on 2026-12-15 after the smoke test (09:25:44Z to 09:26:56Z). No telemetry configuration was changed. The resource name and application id are omitted.

## Reproduce
```bash
# MSYS_NO_PATHCONV stops Git Bash from rewriting the resource id.
export MSYS_NO_PATHCONV=1
AID=$(az resource show -g thinkschool-rg -n <app-insights-resource> \
      --resource-type microsoft.insights/components --query properties.AppId -o tsv)
az rest --resource https://api.applicationinsights.io --method post \
  --url "https://api.applicationinsights.io/v1/apps/$AID/query" \
  --body '{"query":"<KQL below>"}' --query "tables[0].rows" -o tsv
```

## Query 1 (requests)
```kusto
requests
| where timestamp > datetime(2026-12-15T09:20:00Z)
| summarize n=count(), maxdur=max(duration) by resultCode, name
| order by name asc
```
Result, copied from the captured output. Columns: resultCode, name, n, maxdur (ms):
```
401	DELETE /api/collections/{id:int}/items/{quoteId:int}	1	0.8063
401	DELETE /api/quotes/{id:int}	1	2.1577
404	GET /api/collections/{id:int}	1	335.6626
404	GET /api/does-not-exist	1	0.8874
400	GET /api/quotes/	3	106.2673
200	GET /api/quotes/	2	1456.6231
404	GET /api/quotes/abc	1	1.6688
404	GET /api/quotes/{id:int}	1	147.9717
200	GET /health	57	113.7161
200	HEAD /health	1	0.6778
400	POST /api/auth/login	1	11.7404
401	POST /api/auth/login	1	9876.1629
400	POST /api/auth/logout	1	76.8532
204	POST /api/auth/logout	1	16.3737
400	POST /api/auth/refresh	1	4.3889
401	POST /api/auth/refresh	1	33.4724
401	POST /api/collections/	1	0.5635
401	POST /api/collections/{id:int}/items	1	0.7728
401	POST /api/quotes/	2	11.3196
405	POST /health	1	0.7957
```
`GET /health` has 57 requests because the platform probes it as well as the 4 smoke requests.

## Query 2 (traces and exceptions)
```kusto
union traces, exceptions
| where timestamp > datetime(2026-12-15T09:20:00Z)
| summarize n=count() by itemType
```
Result: `trace	85`. No `exception` row was returned, so there were no exceptions in the window.

## Not checked
Dependency (database) spans, operation-id correlation across records, and any window other than the one above.
