# Piece 4 - Serilog with correlation IDs

## Where to find the Serilog changes

Mentor feedback: *"Not able to find out the serilog changes."* The Serilog code is production code under `QuotesApi/`, not in this folder (`Day4/piece4/` holds only this documentation and the evidence). The links below are pinned to commit [`fbe2216`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/commit/fbe2216359c9736e49ff9e2bc2f4b1da194f05b7), the `main` commit this README was checked against.

| What | Where |
| --- | --- |
| Original implementation | [PR #17](https://github.com/thinkbridge-rnd/thinkschool-Kavin/pull/17), merge commit [`88a8672`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/commit/88a8672) (13 files; the Serilog files below are all in it) |
| Serilog registration (`AddSerilogLogging`, `Enrich.FromLogContext()`) | [`QuotesApi/Extensions/LoggingExtensions.cs` L21-33](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/fbe2216359c9736e49ff9e2bc2f4b1da194f05b7/QuotesApi/Extensions/LoggingExtensions.cs#L21-L33) |
| Request logging wiring (`UseCorrelatedRequestLogging`) | [`LoggingExtensions.cs` L37-47](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/fbe2216359c9736e49ff9e2bc2f4b1da194f05b7/QuotesApi/Extensions/LoggingExtensions.cs#L37-L47) |
| Correlation middleware (TraceId in `LogContext`) | [`QuotesApi/Middleware/TraceIdLogContextMiddleware.cs` L19-31](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/fbe2216359c9736e49ff9e2bc2f4b1da194f05b7/QuotesApi/Middleware/TraceIdLogContextMiddleware.cs#L19-L31) |
| Registration and middleware order in `Program.cs` | [L9](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/fbe2216359c9736e49ff9e2bc2f4b1da194f05b7/QuotesApi/Program.cs#L9) (`AddSerilogLogging`), [L23-24](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/fbe2216359c9736e49ff9e2bc2f4b1da194f05b7/QuotesApi/Program.cs#L23-L24) (`UseCorrelatedRequestLogging`, then `ExceptionMiddleware`) |
| Package references | [`QuotesApi/QuotesApi.csproj` L78-79](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/fbe2216359c9736e49ff9e2bc2f4b1da194f05b7/QuotesApi/QuotesApi.csproj#L78-L79) (`Serilog.AspNetCore` 10.0.0, `Serilog.Sinks.Console` 6.1.1) |
| Default levels | [`QuotesApi/appsettings.json` L21-38](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/fbe2216359c9736e49ff9e2bc2f4b1da194f05b7/QuotesApi/appsettings.json#L21-L38): `Default` Information, `Microsoft.AspNetCore` Warning, EF Core SQL Warning |
| Development level | [`QuotesApi/appsettings.Development.json` L2-8](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/fbe2216359c9736e49ff9e2bc2f4b1da194f05b7/QuotesApi/appsettings.Development.json#L2-L8): EF Core SQL Debug |
| Tests | [`CorrelatedLoggingTests.cs`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/fbe2216359c9736e49ff9e2bc2f4b1da194f05b7/QuotesApi/Quotes.Tests.Integration/CorrelatedLoggingTests.cs) (11 tests), [`CapturingLogSink.cs`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/fbe2216359c9736e49ff9e2bc2f4b1da194f05b7/QuotesApi/Quotes.Tests.Integration/CapturingLogSink.cs) |
| Runtime evidence | [Information and above, 6 events](evidence/02-add-item-request-information-events.jsonl); [all 30 events of the request](evidence/01-add-item-request-all-30-events.jsonl); section 5 |

OpenTelemetry (Piece 5) and Application Insights (Piece 6) were added later on top of this setup and are preserved; section 2 shows the current code, including the Piece 6 `writeToProviders` change.

## 1. Assessment requirements and status

**Evidence status.** Test counts, coverage percentages, mutation results and the log evidence below are **local** (Windows, Docker Desktop, 2026-12-10). **GitHub Actions** passed all three CI jobs on [PR #17](https://github.com/thinkbridge-rnd/thinkschool-Kavin/pull/17) (section 6.1). The CI run proves every job and the 70% overall coverage gate passed; its exact coverage percentage and test counts were not read, so they are not claimed here.

| # | Requirement | Status |
| --- | --- | --- |
| 1 | Replace the default logging provider with Serilog | **Met.** `AddSerilog` registers Serilog as the `ILoggerFactory`; all `ILogger<T>` code is unchanged |
| 2 | Serilog.AspNetCore and Serilog.Sinks.Console | **Met.** 10.0.0 and 6.1.1 (Apache-2.0, `net10.0`, no known vulnerabilities on nuget.org) |
| 3 | Structured message templates | **Met.** Every log call uses a template; none is interpolated. `@mt` and typed properties appear in the output |
| 4 | `Enrich.FromLogContext()` | **Met.** Set in code, so configuration cannot remove it |
| 5 | Every application log within a request shares its TraceId | **Met.** Proven by tests and by a real request (section 5) |
| 6 | Levels from configuration: app Information, `Microsoft.AspNetCore` Warning, EF Core SQL Debug only in Development | **Met.** `appsettings.json` and `appsettings.Development.json` (section 3) |
| 7 | Five or more genuine structured events from one request, same TraceId | **Met.** 30 events from one `POST /api/collections/1/items` (HTTP 200), all with the same TraceId; the six at Information are shown verbatim (section 5) |
| 8 | Documentation with actual evidence | This file |

This table describes the original Piece 4 delivery. OpenTelemetry and Application Insights were added in later pieces; custom correlation headers were not added.

## 2. Serilog setup

`Extensions/LoggingExtensions.cs` (L11-47 at `fbe2216`, copied unchanged):

```csharp
    // Serilog becomes the ILoggerFactory behind every ILogger<T>. Levels and sinks come
    // from the "Serilog" configuration section. ReadFrom.Services adds sinks registered
    // in DI; the integration tests use it to capture events.
    //
    // Must be registered before AddAzureMonitorExport. It first removes the framework's
    // default ILoggerProviders (console, debug, EventSource, EventLog): Serilog's console sink
    // is the only console output. writeToProviders then passes every event Serilog keeps
    // to the providers registered later, which is only the OpenTelemetry provider that
    // UseAzureMonitor adds; with Azure Monitor off there are none. Calling this after
    // AddAzureMonitorExport would remove that provider and silently stop log export.
    public static IServiceCollection AddSerilogLogging(this IServiceCollection services) =>
        services
            .AddLogging(logging => logging.ClearProviders())
            .AddSerilog(
                (provider, logger) => logger
                    .ReadFrom.Configuration(provider.GetRequiredService<IConfiguration>())
                    .ReadFrom.Services(provider)
                    .Enrich.FromLogContext(),
                // Without this, AddSerilog replaces the process-wide Log.Logger and writes
                // through it, so hosts in the same process (parallel test hosts) would share
                // one logger, and disposing any host would silence the others.
                preserveStaticLogger: true,
                writeToProviders: true);

    // Must run before ExceptionMiddleware: the completion event then reports the final
    // status code that ExceptionMiddleware wrote, and both run inside the TraceId scope.
    public static WebApplication UseCorrelatedRequestLogging(this WebApplication app)
    {
        app.UseMiddleware<TraceIdLogContextMiddleware>();

        // With preserveStaticLogger the static Log.Logger is not this host's logger, so
        // the request-logging middleware must be given the registered one.
        var logger = app.Services.GetRequiredService<Serilog.ILogger>();
        app.UseSerilogRequestLogging(options => options.Logger = logger);

        return app;
    }
```

Two details come from reading the Serilog.Extensions.Hosting and Serilog.AspNetCore 10.0.0 source, and each has a test and a mutation check (section 7):

- **`preserveStaticLogger: true`.** By default `AddSerilog` assigns the static `Log.Logger`, and the factory writes through it. Parallel test hosts would then log into each other's sinks.
- **`options.Logger = logger`.** `RequestLoggingMiddleware` falls back to the static `Log.Logger` when no logger is given. With the static logger preserved, request completion events would be lost.

`IConfiguration` is read from the service provider, not `builder.Configuration`, so settings added later by a host (the test factory) are seen.

`Middleware/TraceIdLogContextMiddleware.cs` (L19-31 at `fbe2216`, copied unchanged):

```csharp
    public async Task InvokeAsync(HttpContext context)
    {
        // ASP.NET Core starts an Activity for each request, so this matches the @tr
        // field Serilog records. TraceIdentifier covers the case where no Activity exists.
        var traceId = Activity.Current?.TraceId.ToHexString() ?? context.TraceIdentifier;

        // LogContext is AsyncLocal: the property flows through every await in this
        // request only, and disposing the scope removes it when the request ends.
        using (LogContext.PushProperty(LoggingExtensions.TraceIdProperty, traceId))
        {
            await _next(context);
        }
    }
```

Serilog already copies `Activity.Current.TraceId` onto every event as `@tr`. The middleware adds the same value as a named `TraceId` property, which any formatter, sink or query can use.

**Why `Activity.Current.TraceId`, with `HttpContext.TraceIdentifier` only as a fallback.** This differs on purpose from the common example that uses `context.TraceIdentifier` alone. ASP.NET Core starts a W3C `Activity` for every request and honours an incoming `traceparent` header. Its trace id is the same one that OpenTelemetry spans (Piece 5), Application Insights (Piece 6) and Serilog's `@tr` carry, so one id finds the logs, the trace and the Azure telemetry. `TraceIdentifier` (for example `0HNQ...:00000001`) is a Kestrel connection and request counter that matches none of them. It is used only when no `Activity` exists.

**Why the downstream request is awaited inside the scope.** `LogContext.PushProperty` is `AsyncLocal` and is removed when the returned scope is disposed. If the middleware returned `_next(context)` without `await`, the `using` would dispose the scope as soon as the pipeline first yielded, and every later event (the repository, the completion event, exception logs) would lose `TraceId`. Awaiting keeps the scope open until the whole request, including the exception handler, has finished, and the `AsyncLocal` flow keeps concurrent requests apart (`ConcurrentRequests_EachRequestsEvents_CarryOnlyItsOwnTraceId`).

## 3. Configuration

`appsettings.json` (the old `Logging` section was removed: Serilog does not read it, so keeping it would mislead):

```json
  "Serilog": {
    "Using": [ "Serilog.Sinks.Console" ],
    "MinimumLevel": {
      "Default": "Information",
      "Override": {
        "Microsoft.AspNetCore": "Warning",
        "Microsoft.EntityFrameworkCore.Database.Command": "Warning"
      }
    },
    "WriteTo": [
      {
        "Name": "Console",
        "Args": {
          "formatter": "Serilog.Formatting.Compact.CompactJsonFormatter, Serilog.Formatting.Compact"
        }
      }
    ]
  },
```

`appsettings.Development.json`, **Serilog-specific excerpt** (not the complete file; the current file also has an unrelated `OpenTelemetry:Otlp:Endpoint` section from Piece 5, omitted here):

```json
{
  "Serilog": {
    "MinimumLevel": {
      "Override": {
        "Microsoft.EntityFrameworkCore.Database.Command": "Debug"
      }
    }
  }
}
```

EF Core logs every successful command (`CommandExecuted`, with its SQL) at Information. Before this piece that meant routine SQL was logged in **every** environment. Now the category is at Warning outside Development:

| Environment | `Database.Command` events logged |
| --- | --- |
| Development | Routine commands (Debug and Information) **and** failures |
| Production, Testing and others | Warning and Error only. **A failed command is still logged at Error (`CommandError`), with its SQL text**, so database failures stay diagnosable |

Sensitive-data logging stays disabled in every environment, so EF Core masks **bound parameter values** as `'?'` in its command events, routine and error alike. That masking has limits: it does not sanitize literals written into the SQL text itself, or exception messages (for example a database error that quotes a value). Those would be logged as they are. The application's queries use bound parameters, and the tests found no tested value in the logs, but this is evidence for the tested paths, not a guarantee.

## 4. Middleware order

`Program.cs`:

```csharp
// Outermost: the TraceId scope and request completion logging wrap everything below.
app.UseCorrelatedRequestLogging();
app.UseMiddleware<ExceptionMiddleware>();
```

| Order | Middleware | Why here |
| --- | --- | --- |
| 1 | `TraceIdLogContextMiddleware` | Everything below runs inside the `TraceId` scope, including the completion event |
| 2 | `UseSerilogRequestLogging` | Wraps the exception handler, so it logs the **final** status code (for example 500) |
| 3 | `ExceptionMiddleware` | Logs the exception once and writes ProblemDetails |
| 4 | `UseAuthentication`, `UseAuthorization`, endpoints | Unchanged |

If request logging ran inside `ExceptionMiddleware`, it would see the raw exception, attach it to the completion event, and the exception would be logged twice. Mutation P3 (section 7) shows a test catches this.

## 5. Actual correlated log lines

**Run (local, 2026-12-15, commit `fbe2216`).**
- Release build of the API, `ASPNETCORE_ENVIRONMENT=Development`, `http://127.0.0.1:5299`.
- Data: a temporary SQLite file outside the repository, deleted afterwards. Credentials: a random signing key and a synthetic seed user, passed only as process environment variables.
- External export off: `OpenTelemetry__Otlp__Endpoint` set empty and `ApplicationInsights__Enabled=false`.
- Requests: log in, create a quote, create a collection, then **one** `POST /api/collections/1/items` with body `{"quoteId":1}` and the header `traceparent: 00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01`. **Response: HTTP 200.**

**What the request produced.** 30 events, every one with `@tr` = `4bf92f3577b34da6a3ce929d0e0e4736` (the trace id sent in `traceparent`) and a `TraceId` property equal to `@tr`. 24 are EF Core Debug events (command creation, data readers), which exist only in Development. The six events at Information, copied verbatim from the console (long because EF Core includes the SQL text):

```json
{"@t":"2026-12-15T13:12:10.0902902Z","@mt":"Executed DbCommand ({elapsed}ms) [Parameters=[{parameters}], CommandType='{commandType}', CommandTimeout='{commandTimeout}']{newLine}{commandText}","@tr":"4bf92f3577b34da6a3ce929d0e0e4736","@sp":"54b9ec816ef77293","elapsed":"1","parameters":"@id='?' (DbType = Int32)","commandType":"Text","commandTimeout":30,"newLine":"\r\n","commandText":"SELECT \"c1\".\"Id\", \"c1\".\"Name\", \"c1\".\"OwnerId\", \"c1\".\"Version\", \"c0\".\"CollectionId\", \"c0\".\"QuoteId\", \"c0\".\"AddedAt\"\r\nFROM (\r\n    SELECT \"c\".\"Id\", \"c\".\"Name\", \"c\".\"OwnerId\", \"c\".\"Version\"\r\n    FROM \"Collections\" AS \"c\"\r\n    WHERE \"c\".\"Id\" = @id\r\n    LIMIT 2\r\n) AS \"c1\"\r\nLEFT JOIN \"CollectionItems\" AS \"c0\" ON \"c1\".\"Id\" = \"c0\".\"CollectionId\"\r\nORDER BY \"c1\".\"Id\", \"c0\".\"CollectionId\"","EventId":{"Id":20101,"Name":"Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted"},"SourceContext":"Microsoft.EntityFrameworkCore.Database.Command","RequestId":"0HNQQLK35BVAK:00000001","RequestPath":"/api/collections/1/items","ConnectionId":"0HNQQLK35BVAK","TraceId":"4bf92f3577b34da6a3ce929d0e0e4736"}
{"@t":"2026-12-15T13:12:10.1054148Z","@mt":"Executed DbCommand ({elapsed}ms) [Parameters=[{parameters}], CommandType='{commandType}', CommandTimeout='{commandTimeout}']{newLine}{commandText}","@tr":"4bf92f3577b34da6a3ce929d0e0e4736","@sp":"fa40bda1449e5488","elapsed":"0","parameters":"@id='?' (DbType = Int32)","commandType":"Text","commandTimeout":30,"newLine":"\r\n","commandText":"SELECT \"q\".\"Id\", \"q\".\"Author\", \"q\".\"IsDeleted\", \"q\".\"OwnerId\", \"q\".\"Text\"\r\nFROM \"Quotes\" AS \"q\"\r\nWHERE NOT (\"q\".\"IsDeleted\") AND \"q\".\"Id\" = @id\r\nLIMIT 1","EventId":{"Id":20101,"Name":"Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted"},"SourceContext":"Microsoft.EntityFrameworkCore.Database.Command","RequestId":"0HNQQLK35BVAK:00000001","RequestPath":"/api/collections/1/items","ConnectionId":"0HNQQLK35BVAK","TraceId":"4bf92f3577b34da6a3ce929d0e0e4736"}
{"@t":"2026-12-15T13:12:10.1273652Z","@mt":"Executed DbCommand ({elapsed}ms) [Parameters=[{parameters}], CommandType='{commandType}', CommandTimeout='{commandTimeout}']{newLine}{commandText}","@tr":"4bf92f3577b34da6a3ce929d0e0e4736","@sp":"090b4d90030bf1fc","elapsed":"0","parameters":"@p0='?' (DbType = Int32), @p1='?' (DbType = Int32), @p2='?' (DbType = DateTimeOffset)","commandType":"Text","commandTimeout":30,"newLine":"\r\n","commandText":"INSERT INTO \"CollectionItems\" (\"CollectionId\", \"QuoteId\", \"AddedAt\")\r\nVALUES (@p0, @p1, @p2);","EventId":{"Id":20101,"Name":"Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted"},"SourceContext":"Microsoft.EntityFrameworkCore.Database.Command","RequestId":"0HNQQLK35BVAK:00000001","RequestPath":"/api/collections/1/items","ConnectionId":"0HNQQLK35BVAK","TraceId":"4bf92f3577b34da6a3ce929d0e0e4736"}
{"@t":"2026-12-15T13:12:10.1324880Z","@mt":"Executed DbCommand ({elapsed}ms) [Parameters=[{parameters}], CommandType='{commandType}', CommandTimeout='{commandTimeout}']{newLine}{commandText}","@tr":"4bf92f3577b34da6a3ce929d0e0e4736","@sp":"265cb641a77677ba","elapsed":"2","parameters":"@p1='?' (DbType = Int32), @p0='?' (DbType = Guid), @p2='?' (DbType = Guid)","commandType":"Text","commandTimeout":30,"newLine":"\r\n","commandText":"UPDATE \"Collections\" SET \"Version\" = @p0\r\nWHERE \"Id\" = @p1 AND \"Version\" = @p2\r\nRETURNING 1;","EventId":{"Id":20101,"Name":"Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted"},"SourceContext":"Microsoft.EntityFrameworkCore.Database.Command","RequestId":"0HNQQLK35BVAK:00000001","RequestPath":"/api/collections/1/items","ConnectionId":"0HNQQLK35BVAK","TraceId":"4bf92f3577b34da6a3ce929d0e0e4736"}
{"@t":"2026-12-15T13:12:10.1472026Z","@mt":"Updated collection {CollectionId}","@tr":"4bf92f3577b34da6a3ce929d0e0e4736","@sp":"fe465da33d3a5f59","CollectionId":1,"SourceContext":"QuotesApi.Repositories.CollectionRepository","RequestId":"0HNQQLK35BVAK:00000001","RequestPath":"/api/collections/1/items","ConnectionId":"0HNQQLK35BVAK","TraceId":"4bf92f3577b34da6a3ce929d0e0e4736"}
{"@t":"2026-12-15T13:12:10.1491987Z","@mt":"HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms","@r":["132.6529"],"@tr":"4bf92f3577b34da6a3ce929d0e0e4736","@sp":"245ad82590e91e62","RequestMethod":"POST","RequestPath":"/api/collections/1/items","StatusCode":200,"Elapsed":132.6529,"SourceContext":"Serilog.AspNetCore.RequestLoggingMiddleware","TraceId":"4bf92f3577b34da6a3ce929d0e0e4736","RequestId":"0HNQQLK35BVAK:00000001","ConnectionId":"0HNQQLK35BVAK"}
```

| # | Type | Level | SourceContext | Template (`@mt`, shortened) |
| --- | --- | --- | --- | --- |
| 1 | EF Core | Information | `Microsoft.EntityFrameworkCore.Database.Command` | `Executed DbCommand ({elapsed}ms) [Parameters=[{par...` |
| 2 | EF Core | Information | `Microsoft.EntityFrameworkCore.Database.Command` | `Executed DbCommand ({elapsed}ms) [Parameters=[{par...` |
| 3 | EF Core | Information | `Microsoft.EntityFrameworkCore.Database.Command` | `Executed DbCommand ({elapsed}ms) [Parameters=[{par...` |
| 4 | EF Core | Information | `Microsoft.EntityFrameworkCore.Database.Command` | `Executed DbCommand ({elapsed}ms) [Parameters=[{par...` |
| 5 | Application | Information | `QuotesApi.Repositories.CollectionRepository` | `Updated collection {CollectionId}` |
| 6 | Request completion | Information | `Serilog.AspNetCore.RequestLoggingMiddleware` | `HTTP {RequestMethod} {RequestPath} responded {Stat...` |

`Information` is the default in the Compact JSON format, so `@l` is omitted for it; the Debug events carry `"@l":"Debug"`.

How to read them:

- **Structured:** the template is in `@mt` and the values are separate typed properties, for example `"CollectionId":1`, `"StatusCode":200` (a number) and `"Elapsed":132.6529`.
- **Application event (5):** `Updated collection {CollectionId}` from `CollectionRepository`. **Request completion (6):** `POST /api/collections/1/items` responded `200` in 132.6529 ms.
- **EF Core events (1-4):** the four SQL commands of the request. SQL parameters appear as `'?'`: values are not logged (sensitive data logging is not enabled).
- Events written outside a request (startup, migrations, seeding) have no `@tr` and are not part of this trace.

**Evidence files and checks.**
- [`evidence/02-add-item-request-information-events.jsonl`](evidence/02-add-item-request-information-events.jsonl): the six events above. [`evidence/01-add-item-request-all-30-events.jsonl`](evidence/01-add-item-request-all-30-events.jsonl): all 30 events of the request. Both are filtered by trace id from the real console output, not reconstructed.
- **One disclosed redaction:** in the 30-event file, the `server` property of eight EF Core data-reader events (lines 6, 7, 13, 14, 20, 21, 27 and 28: "Closing data reader" and "A data reader ... is being disposed") held the full local path of the temporary database. It was replaced with `<temp-dir>/evidence.db`. Nothing else was changed. The six-event file contains none of these events.
- A script searched the whole console output for the password, signing key, access token (and its payload and signature), `Bearer`, `Authorization` and the seed email. **None were found.**
- This run replaces the earlier one (2026-12-10, trace `faba86068d989ebf49e567cb424e4862`, same shape). It also shows that a trace id sent in `traceparent` is the one logged.

## 6. Tests and coverage (local, Release, Docker)

| Project | Before (Piece 2) | After | New | Duration |
| --- | --- | --- | --- | --- |
| `Quotes.Tests.Unit` | 185 | **185** | 0 | 0.3 s |
| `Tests.Domain` | 29 | **29** | 0 | 1 s |
| `Quotes.Tests.Integration` (SQLite) | 325 | **336** | 11 | 18 s |
| `Quotes.Tests.SqlServer` (SQL Server 2022) | 17 | **17** | 0 | 29 s |
| **Total** | **556** | **567** | **11** | |

- **Results.** All passed: 0 failed, 0 skipped. `check_trx.py` agreed for all four TRX files. These figures are from the run after the independent review (section 7.1); coverage is identical to the first run because the review changed only tests.
- **Build.** Release: 0 errors. The 5 warnings are the existing NU1903 advisory for the transitive `Microsoft.Bcl.Cryptography` 10.0.2, unrelated to this piece.
- **Containers.** Testcontainers left 0 containers behind.

### 6.1 GitHub Actions verification

**[Run #32](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/48507899910), branch `day4-serilog-correlation`, triggered by `pull_request` for [PR #17](https://github.com/thinkbridge-rnd/thinkschool-Kavin/pull/17): success**, as reported from the GitHub Actions run page.

| Job | Result |
| --- | --- |
| Build and test (.NET 10, Release) | **passed**, 1 min 7 s |
| SQL Server 2022 integration tests (Testcontainers) | **passed**, 1 min 15 s |
| Coverage gate (QuotesApi line coverage) | **passed**, 20 s |
| Total duration | 1 min 40 s |
| Artifacts | 4 |

What this proves, through the existing workflow's checks (Piece 1):

- the solution builds in Release on Linux;
- in all four test projects, every test executed and passed, none was skipped, and at least one test ran (`check_trx.py`);
- all four coverage reports were present, and the merged overall `QuotesApi` line coverage was at least 70% (coverage gate).

**Not read from CI, so not claimed:** the exact coverage percentage in the gate's job summary, the per-project test counts, and the commit SHA shown on the run page. The only commit on this branch when PR #17 was opened was `9379535`, so the run tested that commit (merged with `main`); this is inferred, not read from the run page. The figures in section 6 (567 tests, 98.38% lines, 97.04% branches) are **local**.

| Coverage (merged, ReportGenerator 5.6.3) | Piece 2 | Piece 4 |
| --- | --- | --- |
| Overall lines | 98.36% (2532/2574) | **98.38% (2555/2597)**; 70% gate passed |
| Overall branches | 97.74% (260/266) | 97.04% (262/270) |
| Authentication lines | 99.85% (689/690) | 99.85% (689/690) |
| `LoggingExtensions`, `TraceIdLogContextMiddleware` | | 100% of lines |

**Why branch coverage fell slightly.** The middleware's `Activity.Current?.… ?? context.TraceIdentifier` adds four branches; two are uncovered. They are the no-`Activity` fallback, which never runs because ASP.NET Core always starts an `Activity` here. That fallback is defensive and kept on purpose.

**New tests (`CorrelatedLoggingTests`, 11 cases):**

| Test | Proves |
| --- | --- |
| `CreateQuote_AppAndCompletionEvents_UseTemplatesWithTypedProperties` | The `@mt` template; `QuoteId` is a typed `int`. The completion event has `POST`, path, `StatusCode` 201 (`int`) and `Elapsed` (`double`) |
| `AddCollectionItem_InDevelopment_EveryEventOfTheRequestSharesOneTraceId` | With the real Development configuration, every event of one request (at least 5, from EF Core, the repository and the completion) has the same `@tr` and `TraceId` |
| `ConcurrentRequests_EachRequestsEvents_CarryOnlyItsOwnTraceId` | 20 concurrent requests with their own `traceparent`. Each trace has exactly its own `Created quote` (matching id) and its own completion. No `TraceId` leaked between requests in the test |
| `SequentialRequestsWithoutTraceparent_GetDifferentTraceIds` | The server generates a new trace id for each request |
| `UnhandledException_ErrorAndCompletionEvents_ShareTheTraceIdAndReport500` | A real database failure (SQLite trigger) returns 500 with the generic detail `An unexpected error occurred.`; the synthetic internal message and `SQLite` are absent from the response but present in the logged exception. One Error event with the exception and one Error completion (status 500, no second exception), same TraceId |
| `InProduction_FailedDatabaseCommand_IsLoggedAsAnErrorWithMaskedParameters` | In Production a failing `INSERT` produces exactly one `Database.Command` event: Error, `CommandError`, with the SQL text and `'?'` parameters. The synthetic values bound to it appear in no event. EF Core attaches no exception to `CommandError`; the database message is in `ExceptionMiddleware`'s Error event, with the same TraceId |
| `OutsideDevelopment_SqlCommandsAndAspNetCoreInformation_AreNotLogged` (Testing, Production) | No routine SQL events when nothing fails. No `Microsoft.AspNetCore` event below Warning, including JwtBearer on a 401. Nothing below Information |
| `InDevelopment_SqlCommandsAreLoggedAtDebug_AndStartupEventsHaveNoTraceId` | SQL at Debug and Information; other categories unchanged. The startup seed event has no TraceId |
| `InDevelopment_LogsNeverContainCredentialsTokensOrConnectionString` | With SQL logging on, none of the tested values appear: password, hash, JWTs, refresh tokens, their hashes, signing key, connection string, `Bearer ` |
| `ParallelHosts_EachHostsSink_ReceivesOnlyItsOwnEvents` | Two hosts in one process do not receive each other's events |

**Changes to existing tests:**

- **`CapturingLoggerProvider` became `CapturingLogSink`.** It is a Serilog sink with the same `Entries` API, which is needed because Serilog no longer forwards events to Microsoft providers.
  - The existing log tests (`Logs_NeverContain…`, `Reuse_IsLogged…`, `DevelopmentUserSeedTests`) pass **unchanged**.
  - `Text` still contains the message, every property as `Key=Value` (raw values) and the exception.
  - `CaptureAllLogs` now lowers every configured Serilog level to Verbose, so the secret scans still see framework and SQL logs (the JwtBearer assertion still holds).
- **One strengthened assertion.** `Logs_NeverContainPasswordsHashesSigningKeyOrTokens` now also checks the refresh-token hash. No assertion was removed or weakened.

## 7. Mutation verification

Each mutation changed one line, built, ran `CorrelatedLoggingTests` and restored the original bytes; the working tree was verified identical afterwards. **7 of 7 were detected across two runs:**

- **P1–P6:** the original implementation verification, against the new code and configuration (saved log: `mutate_p4.log`, 6 KILLED).
- **P7:** the follow-up review, against the test host's DbContext options (saved log: `review-1/sensitive-data-mutation.log`, KILLED).

| Mutation | Result |
| --- | --- |
| P1: remove `.Enrich.FromLogContext()` | Killed (3 tests) |
| P2: `preserveStaticLogger: false` | Killed (parallel-host test) |
| P3: request logging inside `ExceptionMiddleware` | Killed (exception test: completion carried the exception) |
| P4: request logger not passed | Killed (5 tests: no completion events) |
| P5: Development SQL override removed | Killed (3 tests) |
| P6: `Microsoft.AspNetCore` at Information | Killed (5 tests) |
| P7 (follow-up review): `EnableSensitiveDataLogging()` added to the test host's DbContext | Killed (`InProduction_FailedDatabaseCommand…`: the real values replaced `'?'`) |

P1 to P6 ran before the independent review. They were not repeated because the review changed no production code (the production files were verified byte-identical).

### 7.1 Independent review (Copilot)

| Finding | Resolution |
| --- | --- |
| Medium: the Warning threshold hides routine SQL outside Development, but Warning and Error events can still contain SQL text | Thresholds kept, so database errors stay diagnosable. The inaccurate claims that SQL is never logged in Production were corrected (sections 3, 8 and 9). New test `InProduction_FailedDatabaseCommand_IsLoggedAsAnErrorWithMaskedParameters`, and mutation P7 |
| Low: the exception test did not check the response | `UnhandledException_…` now asserts status 500, the generic detail `An unexpected error occurred.`, and that the synthetic internal message and `SQLite` are absent from the response. The existing TraceId, error-event and completion assertions are unchanged |

### 7.2 Independent review of the mentor-feedback corrections (Copilot)

**Result: APPROVED WITH LIMITATIONS.** 0 Critical, 0 High, 0 Medium, 2 Low. Both Low findings are resolved: the `appsettings.Development.json` sample is now labelled as a Serilog-specific excerpt (the unrelated OpenTelemetry section is omitted), and the redaction note now names all eight affected events.

What Copilot verified remotely: PR #17 and merge commit `88a8672`, and the primary pinned `LoggingExtensions.cs` link. It manually inspected all 30 events, found that the six Information events match this README, and identified no sensitive information.

Limitations, stated plainly:
- Copilot's shell commands failed at startup. It could not run `git diff`, parse the JSON programmatically or rerun tests.
- It did not reproduce the runtime capture.
- Only selected GitHub links were verified remotely.
- The 24 passing focused tests (`CorrelatedLoggingTests` 11, `TracingTests` 13) were run by Claude locally, not by Copilot.

This is not an unrestricted independent approval.

## 8. Security considerations

- **What is logged, and what was checked.** No application log statement includes a password, hash, token, `Authorization` header or connection string.
  - Request logging logs method, path (without query string), status and duration only.
  - EF Core sensitive-data logging stays off, so **bound parameter values** in EF command events are `'?'`. This does not sanitize SQL literals or exception messages (section 3).
  - The tests and the real run searched for specific sensitive values and found none (sections 5 and 6). That is evidence for the tested paths and values, not a guarantee for every possible log event.
- **Routine SQL only in Development.** Outside Development, EF Core logs SQL text only at Warning or above, for example when a command fails (Error, `CommandError`), with bound parameter values masked. A test covers the failure case in Production.
- **TraceId is for correlation only.**
  - A client may send its own `traceparent`, which ASP.NET Core honours for distributed tracing. ASP.NET Core uses the value only if it is a well-formed W3C trace id (hex). Malformed values were not tested here.
  - The application does not use it for authentication, authorization or ownership.
- **No new network dependency.** Console output only; nothing is sent to an external service.

## 9. Known limitations

- **Startup logs have no TraceId** (migrations, the seed user). No request exists yet; this is expected.
- **Debug SQL logging is verbose.** In Development each SQL command produces seven events (four commands gave 28 of the request's 30). That is what the assessment asks for, and it is Development only.
- **Logs are not durable.** Console is the only sink. Production would add a durable sink or collector; out of scope.
- **Changed defaults.** JwtBearer Information events (for example the reason for a 401) are now hidden outside Development, by the required `Microsoft.AspNetCore` Warning level. Successful SQL commands are no longer logged in Production; failed commands still are, at Error, with masked parameters.
- **Noisier test output.** Test hosts also write JSON to the console, which `dotnet test` shows only for failed tests.
- **CI evidence is limited to job results.** GitHub Actions passed all three jobs (section 6.1), but the exact CI test counts and coverage were not read. The log evidence (section 5) and mutation checks (section 7) were run locally only.

## 10. Verification commands

```bash
dotnet restore QuotesApi.slnx
dotnet build QuotesApi.slnx --configuration Release --no-restore
dotnet test QuotesApi.slnx --configuration Release --no-build \
  --logger "trx;LogFilePrefix=test-results" --results-directory TestResults \
  --blame-hang-timeout 5m --blame-hang-dump-type none
# Focused:
dotnet test QuotesApi/Quotes.Tests.Integration --configuration Release --no-build \
  --filter "FullyQualifiedName~CorrelatedLoggingTests"
```

**Evidence kept outside the repository** in `C:\Users\Kavin\thinkschool-evidence\day4-piece4\`:

- `console.jsonl`: the full console output of the real run.
- `request.jsonl`: all 30 events of the request.
- `p4-evidence.sh`: the evidence script.
- The coverage summary, Cobertura file and TRX files.
- The mutation script and its log.

## 11. Reflection

### What did you learn this session?

- **Replacing the logging provider changes where logs go.** After `AddSerilog`, Microsoft `ILoggerProvider`s (like the old test capture provider) receive nothing unless `writeToProviders` is set. The test capture had to become a Serilog sink.
- **The static `Log.Logger` is shared by every host in the process.** Library defaults written for one host per process (`preserveStaticLogger: false`, request logging falling back to `Log.Logger`) break parallel test hosts. Reading the package source found this before any test failed.
- **Correlation was mostly already there.** ASP.NET Core's `Activity` gives a W3C TraceId and Serilog records it. The work was making it visible as a property, ordering the middleware correctly, and proving it with tests.
- **Logging levels are a security setting.** EF Core's default Information level was logging every SQL command in Production. A Warning threshold hides routine commands but keeps failures, and that is the right trade-off: error diagnostics stay, and masked parameters keep data out.

### What would break this?

- **Moving `UseCorrelatedRequestLogging()`:**
  - below `ExceptionMiddleware`: completion events would carry the exception (logged twice) instead of the final 500;
  - below `UseAuthorization`: requests rejected with 401 or 403 would have no completion event.
- **Removing `preserveStaticLogger: true`** or the explicit request logger: cross-host log leakage, or no completion events.
- **Removing `Enrich.FromLogContext()`** from the code: the `TraceId` property disappears.
- **Configuration changes:**
  - lowering `Microsoft.AspNetCore` or the SQL category in `appsettings.json`;
  - an environment variable such as `Serilog__MinimumLevel__Default=Debug` in Production;
  - enabling `EnableSensitiveDataLogging`, which puts parameter values (including password hashes and token hashes) into the SQL logs.
- **A new log call that interpolates a string or logs a request DTO or header:** it would break the structured property, or leak data the tests do not know about.
- **Background work started from a request** (for example `Task.Run`) inherits the `LogContext`, but events written after the request ends would carry a finished request's TraceId.
