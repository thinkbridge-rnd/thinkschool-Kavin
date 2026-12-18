# KQL for Application Insights (bonus)

> **Not executed against Azure.** These queries were written for the Application Insights schema but never run against a real workspace. The Day 5 traces were captured only in a local Jaeger. Only the trace data in `evidence/` is verified. Check table and column names in your workspace before relying on them.

The API exports through the Azure Monitor OpenTelemetry exporter (Day 4 Piece 6). `service.name = QuotesApi` becomes `AppRoleName` (`cloud_RoleName` in classic tables). The exporter is expected to record incoming HTTP requests as requests and EF Core command spans as dependencies (not verified here). Adjust the dependency `Type` filter if your data differs.

## Workspace-based tables (`AppRequests`, `AppDependencies`)

### 1. Slow HTTP requests

```kusto
AppRequests
| where TimeGenerated > ago(1h)
| where AppRoleName == "QuotesApi" and DurationMs > 500
| project TimeGenerated, Name, Url, ResultCode, DurationMs, OperationId
| order by DurationMs desc
| take 50
```

### 2. Endpoint-level P95 latency

```kusto
AppRequests
| where TimeGenerated > ago(24h) and AppRoleName == "QuotesApi"
| summarize Requests = count(),
            P50 = percentile(DurationMs, 50),
            P95 = percentile(DurationMs, 95),
            Max = max(DurationMs)
          by Name
| order by P95 desc
```

### 3. Repeated database dependencies (N+1 detector)

Many dependency calls with the same shape inside one operation is the signature seen in the before-fix trace (51 commands for one request).

```kusto
AppDependencies
| where TimeGenerated > ago(1h) and AppRoleName == "QuotesApi"
| where Type !in ("Http", "InProc")
| summarize DbCalls = count(),
            DistinctStatements = dcount(Name),
            TotalDbMs = sum(DurationMs),
            MaxCallMs = max(DurationMs)
          by OperationId
| where DbCalls > 10
| join kind=inner (
    AppRequests
    | where TimeGenerated > ago(1h)
    | project OperationId, RequestName = Name, RequestMs = DurationMs
  ) on OperationId
| project OperationId, RequestName, RequestMs, DbCalls, DistinctStatements, TotalDbMs, MaxCallMs
| order by DbCalls desc
```

Many calls plus a small `MaxCallMs` means cumulative cost, not one slow query.

### 4. Requests and dependencies correlated by operation ID

```kusto
let op = "4ac1ca086571d14554e2a7ce999b5942";   // replace with a real OperationId
union
  (AppRequests     | where OperationId == op | project TimeGenerated, Kind = "request",    Name, DurationMs, Id, ParentId),
  (AppDependencies | where OperationId == op | project TimeGenerated, Kind = "dependency", Name, DurationMs, Id, ParentId)
| order by TimeGenerated asc
```

A dependency's `ParentId` is normally the `Id` of its parent request or span. This is expected behaviour, not checked here.

## Classic tables (`requests`, `dependencies`)

```kusto
// Slow requests
requests
| where timestamp > ago(1h) and cloud_RoleName == "QuotesApi" and duration > 500
| project timestamp, name, url, resultCode, duration, operation_Id
| order by duration desc

// Endpoint P95
requests
| where timestamp > ago(24h) and cloud_RoleName == "QuotesApi"
| summarize count(), P50 = percentile(duration, 50), P95 = percentile(duration, 95) by name
| order by P95 desc

// Repeated dependencies per operation
dependencies
| where timestamp > ago(1h) and cloud_RoleName == "QuotesApi" and type !in ("Http", "InProc")
| summarize DbCalls = count(), TotalDbMs = sum(duration), MaxCallMs = max(duration) by operation_Id
| where DbCalls > 10
| join kind=inner (requests | project operation_Id, requestName = name, requestMs = duration) on operation_Id
| order by DbCalls desc

// Correlate by operation id
let op = "4ac1ca086571d14554e2a7ce999b5942";
union (requests | where operation_Id == op), (dependencies | where operation_Id == op)
| project timestamp, itemType, name, duration, id, operation_ParentId
| order by timestamp asc
```

Classic `duration` is in milliseconds. The id `4ac1ca08...` is the local Jaeger trace ID from this experiment, shown only as a format example. It will not exist in Azure.
