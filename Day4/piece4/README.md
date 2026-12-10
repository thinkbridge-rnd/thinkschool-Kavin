# Piece 4 - Serilog with correlation IDs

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
| 7 | Five or more genuine structured events from one request, same TraceId | **Met.** 30 events from one `POST /api/collections/1/items`; six shown verbatim (section 5) |
| 8 | Documentation with actual evidence | This file |

Application Insights, OpenTelemetry packages and custom correlation headers were not added.

## 2. Serilog setup

`Extensions/LoggingExtensions.cs`:

```csharp
    public static IServiceCollection AddSerilogLogging(this IServiceCollection services) =>
        services.AddSerilog(
            (provider, logger) => logger
                .ReadFrom.Configuration(provider.GetRequiredService<IConfiguration>())
                .ReadFrom.Services(provider)
                .Enrich.FromLogContext(),
            // Without this, AddSerilog replaces the process-wide Log.Logger and writes
            // through it, so hosts in the same process (parallel test hosts) would share
            // one logger, and disposing any host would silence the others.
            preserveStaticLogger: true);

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

`Middleware/TraceIdLogContextMiddleware.cs`:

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

Serilog already copies `Activity.Current.TraceId` onto every event as `@tr`. The middleware adds the same value as a named `TraceId` property, which any formatter, sink or query can use. This uses the W3C trace id that ASP.NET Core creates, so it stays compatible with OpenTelemetry later.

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

`appsettings.Development.json`:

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

**How they were produced.**
- Run: the Release build of the API with `ASPNETCORE_ENVIRONMENT=Development` on `http://127.0.0.1:5299`.
- Data: a temporary SQLite file outside the repository.
- Credentials: a random signing key and a synthetic seed user, both passed only as process environment variables.
- Requests: log in, create a quote, create a collection, then `POST /api/collections/1/items` (HTTP 200).

The script and the full console output are kept outside the repository (section 10).

**What the add-item request produced.**
- 30 events, all with `@tr` = `faba86068d989ebf49e567cb424e4862`, and every one also has `"TraceId"` equal to `@tr`.
- 24 of them are EF Core Debug events (command creation, execution, data readers), which appear only in Development.
- The six Information events, copied verbatim from the console:

```json
{"@t":"2026-12-10T08:11:47.1231441Z","@mt":"Executed DbCommand ({elapsed}ms) [Parameters=[{parameters}], CommandType='{commandType}', CommandTimeout='{commandTimeout}']{newLine}{commandText}","@tr":"faba86068d989ebf49e567cb424e4862","@sp":"61f05bad2e1de565","elapsed":"0","parameters":"@id='?' (DbType = Int32)","commandType":"Text","commandTimeout":30,"newLine":"\r\n","commandText":"SELECT \"c1\".\"Id\", \"c1\".\"Name\", \"c1\".\"OwnerId\", \"c1\".\"Version\", \"c0\".\"CollectionId\", \"c0\".\"QuoteId\", \"c0\".\"AddedAt\"\r\nFROM (\r\n    SELECT \"c\".\"Id\", \"c\".\"Name\", \"c\".\"OwnerId\", \"c\".\"Version\"\r\n    FROM \"Collections\" AS \"c\"\r\n    WHERE \"c\".\"Id\" = @id\r\n    LIMIT 2\r\n) AS \"c1\"\r\nLEFT JOIN \"CollectionItems\" AS \"c0\" ON \"c1\".\"Id\" = \"c0\".\"CollectionId\"\r\nORDER BY \"c1\".\"Id\", \"c0\".\"CollectionId\"","EventId":{"Id":20101,"Name":"Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted"},"SourceContext":"Microsoft.EntityFrameworkCore.Database.Command","RequestId":"0HNQMIKTEOND4:00000001","RequestPath":"/api/collections/1/items","ConnectionId":"0HNQMIKTEOND4","TraceId":"faba86068d989ebf49e567cb424e4862"}
{"@t":"2026-12-10T08:11:47.1430315Z","@mt":"Executed DbCommand ({elapsed}ms) [Parameters=[{parameters}], CommandType='{commandType}', CommandTimeout='{commandTimeout}']{newLine}{commandText}","@tr":"faba86068d989ebf49e567cb424e4862","@sp":"61f05bad2e1de565","elapsed":"0","parameters":"@id='?' (DbType = Int32)","commandType":"Text","commandTimeout":30,"newLine":"\r\n","commandText":"SELECT \"q\".\"Id\", \"q\".\"Author\", \"q\".\"IsDeleted\", \"q\".\"OwnerId\", \"q\".\"Text\"\r\nFROM \"Quotes\" AS \"q\"\r\nWHERE NOT (\"q\".\"IsDeleted\") AND \"q\".\"Id\" = @id\r\nLIMIT 1","EventId":{"Id":20101,"Name":"Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted"},"SourceContext":"Microsoft.EntityFrameworkCore.Database.Command","RequestId":"0HNQMIKTEOND4:00000001","RequestPath":"/api/collections/1/items","ConnectionId":"0HNQMIKTEOND4","TraceId":"faba86068d989ebf49e567cb424e4862"}
{"@t":"2026-12-10T08:11:47.1775610Z","@mt":"Executed DbCommand ({elapsed}ms) [Parameters=[{parameters}], CommandType='{commandType}', CommandTimeout='{commandTimeout}']{newLine}{commandText}","@tr":"faba86068d989ebf49e567cb424e4862","@sp":"61f05bad2e1de565","elapsed":"0","parameters":"@p0='?' (DbType = Int32), @p1='?' (DbType = Int32), @p2='?' (DbType = DateTimeOffset)","commandType":"Text","commandTimeout":30,"newLine":"\r\n","commandText":"INSERT INTO \"CollectionItems\" (\"CollectionId\", \"QuoteId\", \"AddedAt\")\r\nVALUES (@p0, @p1, @p2);","EventId":{"Id":20101,"Name":"Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted"},"SourceContext":"Microsoft.EntityFrameworkCore.Database.Command","RequestId":"0HNQMIKTEOND4:00000001","RequestPath":"/api/collections/1/items","ConnectionId":"0HNQMIKTEOND4","TraceId":"faba86068d989ebf49e567cb424e4862"}
{"@t":"2026-12-10T08:11:47.1809873Z","@mt":"Executed DbCommand ({elapsed}ms) [Parameters=[{parameters}], CommandType='{commandType}', CommandTimeout='{commandTimeout}']{newLine}{commandText}","@tr":"faba86068d989ebf49e567cb424e4862","@sp":"61f05bad2e1de565","elapsed":"0","parameters":"@p1='?' (DbType = Int32), @p0='?' (DbType = Guid), @p2='?' (DbType = Guid)","commandType":"Text","commandTimeout":30,"newLine":"\r\n","commandText":"UPDATE \"Collections\" SET \"Version\" = @p0\r\nWHERE \"Id\" = @p1 AND \"Version\" = @p2\r\nRETURNING 1;","EventId":{"Id":20101,"Name":"Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted"},"SourceContext":"Microsoft.EntityFrameworkCore.Database.Command","RequestId":"0HNQMIKTEOND4:00000001","RequestPath":"/api/collections/1/items","ConnectionId":"0HNQMIKTEOND4","TraceId":"faba86068d989ebf49e567cb424e4862"}
{"@t":"2026-12-10T08:11:47.1863449Z","@mt":"Updated collection {CollectionId}","@tr":"faba86068d989ebf49e567cb424e4862","@sp":"61f05bad2e1de565","CollectionId":1,"SourceContext":"QuotesApi.Repositories.CollectionRepository","RequestId":"0HNQMIKTEOND4:00000001","RequestPath":"/api/collections/1/items","ConnectionId":"0HNQMIKTEOND4","TraceId":"faba86068d989ebf49e567cb424e4862"}
{"@t":"2026-12-10T08:11:47.1888830Z","@mt":"HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms","@r":["215.1218"],"@tr":"faba86068d989ebf49e567cb424e4862","@sp":"61f05bad2e1de565","RequestMethod":"POST","RequestPath":"/api/collections/1/items","StatusCode":200,"Elapsed":215.1218,"SourceContext":"Serilog.AspNetCore.RequestLoggingMiddleware","TraceId":"faba86068d989ebf49e567cb424e4862","RequestId":"0HNQMIKTEOND4:00000001","ConnectionId":"0HNQMIKTEOND4"}
```

How to read them:

- **`@mt`** is the message template and `@tr` the trace id. The template's values are separate typed properties, for example `"CollectionId":1` and `"StatusCode":200`.
- **The completion event** has the HTTP method, path, status code (`200`) and duration (`Elapsed` 215.1218 ms; the first request on a fresh process).
- **`RequestId` and `ConnectionId`** come from ASP.NET Core's own logging scope, which Serilog includes.
- **Startup events have no trace.** Example: `{"@t":"2026-12-10T08:11:44.4231287Z","@mt":"Created development user {UserId}.","UserId":1,"SourceContext":"DevelopmentUserSeed"}` runs before any request exists, so it has no `@tr` and no `TraceId`. This separates startup logs from request logs.
- **Secret check.** The whole console output (251 lines) was searched by script for the password, access token, its signature part, refresh token, refresh-token hash, signing key and the text `Bearer `. **None of these tested values were found.** This covers the captured run only; it does not prove that no other sensitive value could appear.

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
