# Day 4 Piece 5 - OpenTelemetry tracing

**Evidence status.** All figures below are **local** (Windows 11, Docker Desktop 29.10.1, .NET SDK with runtime 10.0.15, 2026-12-10). No GitHub Actions run has been made for this piece yet, so no CI result is claimed.

## Mentor note

- **Setup:** `QuotesApi/Extensions/TelemetryExtensions.cs` registers OpenTelemetry through DI (`AddOpenTelemetry().WithTracing(...)`). It sets the service name `QuotesApi` and adds:
  - ASP.NET Core, EF Core and HttpClient instrumentation;
  - the app's own `ActivitySource` (`QuotesApi`);
  - an OTLP exporter, only when `OpenTelemetry:Otlp:Endpoint` is set.

  `Program.cs` calls it once.
- **Custom span:** `collections.add_item` wraps the real add-quote-to-collection workflow (`AddCollectionItemEndpoint.HandleAsync`). Its tags are the collection ID, the quote ID and an outcome (`added`, `collection_not_found`, `forbidden` or `quote_not_found`).
- **Real trace:** TraceId `d459176841ff4edb2419b939a2caf37a` was exported to Jaeger 2.23.0 from a Development run. It shows `POST /api/collections/{id:int}/items`, then `collections.add_item`, then 4 EF Core spans (SELECT collection, SELECT quote, INSERT item, UPDATE version). The same TraceId is on all 30 Serilog events of that request, and the Serilog `@sp` values equal the Jaeger span IDs.
- **Screenshot:** [evidence/jaeger-trace.png](evidence/jaeger-trace.png), verified against the trace data (section 5).
- **Tests (local, Release):**
  - 580 passed, 0 failed, 0 skipped: 567 existing and 13 new.
  - QuotesApi line coverage 98.41% (2596/2638); the 70% gate is unchanged.
  - 7 of 7 targeted mutations were detected.

## 1. Requirements and status

| Requirement | Status |
| --- | --- |
| OpenTelemetry through DI, service name | Done: `AddOpenTelemetryTracing`, `ConfigureResource(r => r.AddService("QuotesApi"))` |
| ASP.NET Core, EF Core, HttpClient instrumentation | Done; each one is checked by a test and by a mutation check |
| OTLP export, endpoint from configuration | Done: `OpenTelemetry:Otlp:Endpoint`; it is validated at startup |
| Custom business span | Done: `collections.add_item` |
| Jaeger locally in Docker | Done: pinned image, published on localhost only (section 4) |
| Screenshot of nested spans | Done: `evidence/jaeger-trace.png`, verified (section 5) |
| TraceId correlation with Serilog | Done: the same W3C TraceId, verified in tests and in the real run |
| Existing CI tests need no collector | Done: tests never configure an exporter |

## 2. OpenTelemetry setup

### 2.1 Packages (exact versions, verified on nuget.org)

| Package | Version | Notes |
| --- | --- | --- |
| `OpenTelemetry.Extensions.Hosting` | 1.20.1 | Stable |
| `OpenTelemetry.Exporter.OpenTelemetryProtocol` | 1.20.1 | Stable |
| `OpenTelemetry.Instrumentation.AspNetCore` | 1.20.2 | Stable |
| `OpenTelemetry.Instrumentation.Http` | 1.20.2 | Stable |
| `OpenTelemetry.Instrumentation.EntityFrameworkCore` | **1.20.2-beta.1** | **Prerelease.** No stable version has ever been published. |

- **Licence:** all Apache-2.0.
- **Advisories:** `dotnet list package --vulnerable --include-transitive` reports none for the OpenTelemetry packages. The build's NU1903 warning (`Microsoft.Bcl.Cryptography` 10.0.2, through JwtBearer/IdentityModel and SqlClient) is already on `main` and unrelated; it was not changed here.

**Why 1.20.x and not 1.21.0.** Both sets restore and build cleanly on `net10.0`. 1.21.0 is compatible: its `System.Diagnostics.DiagnosticSource` 11.0.0 dependency targets `net10.0`. But it puts an app-local `System.Diagnostics.DiagnosticSource.dll` (v11) in the output, which replaces the copy in the .NET 10 runtime (10.0.15 here). 1.20.x puts none in the output. Keeping 1.20.x means .NET 10 runtime patches keep servicing that assembly. This is a servicing preference, not an incompatibility.

### 2.2 Registration (`QuotesApi/Extensions/TelemetryExtensions.cs`, complete)

```csharp
using System.Diagnostics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace QuotesApi.Extensions;

public static class TelemetryExtensions
{
    public const string ServiceName = "QuotesApi";

    // Absent or empty: spans are still created (so the Serilog TraceId and in-process
    // listeners keep working) but nothing is exported. appsettings.Development.json points
    // it at a local collector; the integration tests force it empty.
    public const string OtlpEndpointSetting = "OpenTelemetry:Otlp:Endpoint";

    // The application's own spans. Created once for the process, as ActivitySource is
    // designed to be; the TracerProvider subscribes to it by name.
    public static readonly ActivitySource ActivitySource = new(ServiceName);

    public static IServiceCollection AddOpenTelemetryTracing(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var otlpEndpoint = ReadOtlpEndpoint(configuration);

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(ServiceName))
            .WithTracing(tracing =>
            {
                // Instrumentation defaults are kept on purpose: no request or response
                // headers, query strings redacted, no SQL parameter values, no exception
                // details. TracingTests checks the attributes that are actually emitted.
                tracing
                    .AddSource(ServiceName)
                    .AddAspNetCoreInstrumentation()
                    .AddEntityFrameworkCoreInstrumentation()
                    .AddHttpClientInstrumentation();

                // Spans are exported in batches on a background thread. If the collector
                // is down, the batch is dropped and the exporter reports it through its
                // EventSource; requests never wait for or fail because of the export.
                if (otlpEndpoint is not null)
                    tracing.AddOtlpExporter(options => options.Endpoint = otlpEndpoint);
            });

        return services;
    }

    // A misspelt endpoint stops startup instead of silently losing every trace. The
    // message never repeats the value: a URL can carry credentials.
    private static Uri? ReadOtlpEndpoint(IConfiguration configuration)
    {
        var value = configuration[OtlpEndpointSetting];
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (!Uri.TryCreate(value, UriKind.Absolute, out var endpoint)
            || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps)
            || endpoint.UserInfo.Length > 0)
        {
            throw new InvalidOperationException(
                $"{OtlpEndpointSetting} must be an absolute http or https URL without user information.");
        }

        return endpoint;
    }
}
```

`Program.cs` (one line, after Serilog):

```csharp
builder.Services.AddSerilogLogging();
builder.Services.AddOpenTelemetryTracing(builder.Configuration);
```

### 2.3 Configuration

`appsettings.json` has no endpoint, so no exporter runs outside Development unless one is configured. `appsettings.Development.json`:

```json
{
  "Serilog": {
    "MinimumLevel": {
      "Override": {
        "Microsoft.EntityFrameworkCore.Database.Command": "Debug"
      }
    }
  },
  "OpenTelemetry": {
    "Otlp": {
      "Endpoint": "http://localhost:4317"
    }
  }
}
```

- **Override** with the environment variable `OpenTelemetry__Otlp__Endpoint`, or set it to empty to turn export off.
- **Invalid values stop startup:** a value that is not an absolute http or https URL, or that contains user information. The error message never repeats the value.
- **The integration tests** force the value empty with `UseSetting`, so they never export, even when a test runs in the Development environment. A test proves this.

### 2.4 Custom span (`QuotesApi/Extensions/CollectionEndpointExtensions.cs`, excerpt)

```csharp
    // The custom span around this workflow. Tags hold only resource IDs and the outcome:
    // never the owner key (it contains Entra tenant and object IDs) or exception messages.
    public const string ActivityName = "collections.add_item";
    public const string CollectionIdTag = "quotes.collection.id";
    public const string QuoteIdTag = "quotes.quote.id";
    public const string OutcomeTag = "quotes.add_item.outcome";
```

```csharp
    public async Task<IResult> HandleAsync(
        int id, AddCollectionItemRequest request, ClaimsPrincipal user, CancellationToken ct)
    {
        // A child of the request span; the EF Core command spans below nest under it.
        // Null when no listener samples it, so every use is null-conditional.
        using var activity = TelemetryExtensions.ActivitySource.StartActivity(ActivityName);
        activity?.SetTag(CollectionIdTag, id);
        activity?.SetTag(QuoteIdTag, request.QuoteId);

        try
        {
            var collection = await _collections.GetByIdAsync(id, ct);
            if (collection is null)
                return Complete(activity, "collection_not_found", Results.NotFound());

            // Resource-based check on the loaded collection. Forbid returns before any write.
            var ownership = await _authorization.AuthorizeAsync(
                user, collection, AuthorizationPolicies.CanModifyOwnCollection);
            if (!ownership.Succeeded)
                return Complete(activity, "forbidden", Results.Forbid());

            var quote = await _quotes.GetByIdAsync(request.QuoteId, ct);
            if (quote is null)
                return Complete(activity, "quote_not_found", Results.NotFound());

            collection.AddItem(request.QuoteId, _clock.UtcNow);
            await _collections.UpdateAsync(collection, ct);

            return Complete(activity, "added", Results.Ok(CollectionEndpointExtensions.ToResponse(collection)));
        }
        catch (Exception ex)
        {
            // The type only: exception messages can include SQL or data values.
            // ExceptionMiddleware still decides the response.
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag("error.type", ex.GetType().FullName);
            throw;
        }
    }

    private static IResult Complete(Activity? activity, string outcome, IResult result)
    {
        activity?.SetTag(OutcomeTag, outcome);
        return result;
    }
```

- **ActivitySource:** `QuotesApi`, one static instance for the process, subscribed by name in the registration.
- **Lifetime:** the whole of `HandleAsync`, so the two reads, the authorization check and the save are all inside it.
- **Parent and children:** the ASP.NET Core request span is the parent, and the EF Core command spans are its children.
- **Not in the tags:** no owner key (it contains Entra tenant and object IDs), no user data, no exception message. An exception records only its type in `error.type`.

### 2.5 Correlation with Serilog

- **No new correlation mechanism.** ASP.NET Core starts one `Activity` per request. OpenTelemetry records it as the server span, and the existing `TraceIdLogContextMiddleware` (Piece 4) reads the same `Activity.Current.TraceId`.
- **Span IDs too.** Serilog also records the current span ID (`@sp`). An event written inside the custom span or an EF Core command span carries that span's ID.

## 3. Actual trace (Development run, real request)

**How it was produced:**
- The API ran from the Release build in Development on `127.0.0.1:5199`.
- It used a temporary SQLite file outside the repository, a newly generated random signing key and seed password (never printed or committed), and Entra ID disabled.
- It exported to the local Jaeger at `http://localhost:4317`.

**Requests, all sent with curl:**
1. log in;
2. create a quote (201);
3. create a collection (201);
4. `POST /api/collections/1/items` (200).

The server generated the trace; no `traceparent` was sent. Sources: Jaeger's `GET /api/v3/traces/{traceId}` and the API's Serilog console output.

**TraceId:** `d459176841ff4edb2419b939a2caf37a`, the same in Jaeger and in Serilog.

| Span (Jaeger) | Instrumentation scope | Kind | Span ID | Parent | Duration |
| --- | --- | --- | --- | --- | --- |
| `POST /api/collections/{id:int}/items` | `Microsoft.AspNetCore` | Server | `22edd38ac5feade3` | none (root) | 217.292 ms |
| `collections.add_item` | `QuotesApi` | Internal | `b98ddbe186dda280` | `22edd38ac5feade3` | 207.230 ms |
| `main`: `SELECT ... FROM "Collections" ... WHERE "c"."Id" = @id` | `OpenTelemetry.Instrumentation.EntityFrameworkCore` | Client | `be29a762a552d5b3` | `b98ddbe186dda280` | 0.783 ms |
| `main`: `SELECT ... FROM "Quotes" ... "q"."Id" = @id` | same | Client | `3bd2682bbc936857` | `b98ddbe186dda280` | 0.484 ms |
| `main`: `INSERT INTO "CollectionItems" ... VALUES (@p0, @p1, @p2)` | same | Client | `b8c1e7faece2c239` | `b98ddbe186dda280` | 0.449 ms |
| `main`: `UPDATE "Collections" SET "Version" = @p0 WHERE ...` | same | Client | `ae1acd854373a413` | `b98ddbe186dda280` | 0.583 ms |

**Attributes:**
- **Server span:** `http.request.method=POST`, `http.route=/api/collections/{id:int}/items`, `http.response.status_code=200`, `url.path=/api/collections/1/items`.
- **Custom span:** `quotes.collection.id=1`, `quotes.quote.id=1`, `quotes.add_item.outcome=added`.
- **Resource:** `service.name=QuotesApi`.
- **Timing:** this was the first call to the endpoint after startup. Almost all of the 207 ms falls outside the four database commands (2.3 ms in total). This is probably first-call work (JIT, EF Core query compilation); that cause is inferred, not measured.

**Matching Serilog events.** The same request produced 30 events with `@tr` = `d459176841ff4edb2419b939a2caf37a`, and every one had the same value in the `TraceId` property. Selected events, with the span ID Serilog recorded:

| Serilog event | `@sp` | Matches Jaeger span |
| --- | --- | --- |
| `Executing DbCommand ...` (collection SELECT) | `be29a762a552d5b3` | EF Core SELECT Collections |
| `Executing DbCommand ...` (quote SELECT) | `3bd2682bbc936857` | EF Core SELECT Quotes |
| `Executing DbCommand ...` (INSERT) | `b8c1e7faece2c239` | EF Core INSERT |
| `Executing DbCommand ...` (UPDATE) | `ae1acd854373a413` | EF Core UPDATE |
| `Updated collection {CollectionId}` (`CollectionId=1`) | `b98ddbe186dda280` | `collections.add_item` |
| `HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms` (`StatusCode=200`, `Elapsed=215.949`) | `22edd38ac5feade3` | request span |

**Sensitive-data check of this run:** the synthetic seed password and the signing key do not occur anywhere in the Jaeger trace JSON or the Serilog output. The SQL in the spans uses parameter placeholders (`@id`, `@p0`), and EF Core instrumentation replaced literals with `?` (`LIMIT ?`, `RETURNING ?`).

The raw trace JSON and the log extract were kept outside the repository; they are run output, not source.

## 4. Jaeger setup

- **Image:** `jaegertracing/jaeger:2.23.0` (Jaeger v2), pinned by its index digest.
- **Digest check:** `docker buildx imagetools inspect jaegertracing/jaeger:2.23.0` returned `sha256:3823829974ccfc2485d2e48b165579091f32295022ae80ca49704e2f4834116e`.
- **Ports:** inside the container the image sets `JAEGER_LISTEN_HOST=0.0.0.0`, and the host publishes every port on `127.0.0.1` only. Traces are stored in memory.

```bash
# Start (UI 16686, OTLP gRPC 4317, OTLP HTTP 4318, localhost only)
docker run -d --name quotesapi-jaeger \
  -p 127.0.0.1:16686:16686 -p 127.0.0.1:4317:4317 -p 127.0.0.1:4318:4318 \
  jaegertracing/jaeger:2.23.0@sha256:3823829974ccfc2485d2e48b165579091f32295022ae80ca49704e2f4834116e

# Ready? (Jaeger 2.23 serves the query API under /api/v3; /api/services returns 404)
curl http://127.0.0.1:16686/api/v3/services

# Run the API in Development (appsettings.Development.json already points at localhost:4317),
# then open http://localhost:16686, choose service QuotesApi, and Find Traces.

# One trace as JSON
curl http://127.0.0.1:16686/api/v3/traces/<traceId>

# Clean up (deletes the in-memory traces)
docker stop quotesapi-jaeger && docker rm quotesapi-jaeger
```

## 5. Screenshot

**To open the trace:**
1. Open `http://localhost:16686/trace/d459176841ff4edb2419b939a2caf37a`.
2. Expand all spans.

![Jaeger trace d459176841ff4edb2419b939a2caf37a: POST /api/collections/{id:int}/items with the collections.add_item span and four nested EF Core spans](evidence/jaeger-trace.png)

**Screenshot verified** against the trace data from Jaeger's API (section 3). Kavin captured it from the running Jaeger instance on 2026-12-10. Jaeger 2.23.0 shows:

- **Header:** `QuotesApi: POST /api/collections/{id:int}/items` with the short TraceId `d459176`, the prefix of `d459176841ff4edb2419b939a2caf37a`.
- **Trace start:** 15:25:23.894 local (UTC+5:30), which is 09:55:23.894 UTC, just before the Serilog events at 09:55:24.04 UTC.
- **Summary:** Duration 217ms, Services 1, Depth 3, Total Spans 6.
- **Request span:** status 200.
- **`collections.add_item`:** 207ms, nested under the request span.
- **Four nested SQLite spans:** 782µs, 484µs, 449µs and 583µs. Jaeger rounds the display; the API data gives 0.783, 0.484, 0.449 and 0.583 ms.

Jaeger labels the database spans `QuotesApi → Users` because EF Core instrumentation set `peer.service=Users` (section 8).

## 6. Tests and coverage (local, Release, Docker)

| Project | Before (Piece 4) | After | New | Duration |
| --- | --- | --- | --- | --- |
| `Quotes.Tests.Unit` | 185 | **185** | 0 | 0.4 s |
| `Tests.Domain` | 29 | **29** | 0 | 1 s |
| `Quotes.Tests.Integration` (SQLite) | 336 | **349** | 13 | 19 s |
| `Quotes.Tests.SqlServer` (SQL Server 2022) | 17 | **17** | 0 | 29 s |
| **Total** | **567** | **580** | **13** | |

- **Results:** 0 failed, 0 skipped. `check_trx.py` agreed for all four TRX files.
- **Build:** 0 errors. The 5 warnings are the existing NU1903 advisory.
- **Stability:** the full integration suite passed 3 times in a row after the final test change.
- **Coverage** (merged with ReportGenerator 5.6.3, `QuotesApi` assembly):

| | Piece 4 | Piece 5 |
| --- | --- | --- |
| Line | 98.38% (2555/2597) | **98.41% (2596/2638 = 98.4079%)** |
| Branch | 97.04% (262/270) | **95.92% (282/294)** |
| 70% line gate | passed | **passed** |

**Rounding.** Percentages here are rounded to two decimal places from the exact counts. The gate script `check_coverage.py` printed `98.40%` because it deliberately rounds down ("never shows more than was measured"), and ReportGenerator's summary shows `98.4%`. All three come from the same 2596 of 2638 lines.

Branch coverage fell because the custom span adds 4 `activity?.` branches whose `null` side never runs: the API always registers a listener for the `QuotesApi` source. These null checks are defensive, as `ActivitySource` requires, and kept on purpose. All other new code has 100% line and branch coverage.

**New tests (`Quotes.Tests.Integration/TracingTests.cs`).** Each request sends its own `traceparent`, and assertions select spans by that TraceId. `SpanCollector` is a `BaseProcessor<Activity>` added to the host's real TracerProvider, and it waits a bounded time with no sleeps.

| Test | Verifies |
| --- | --- |
| `AddCollectionItem_WithTraceparent_NestsCustomSpanAndEfCoreSpansUnderTheRequestSpan` | Server span continues the caller's trace; custom span is its child; every EF Core span is inside the custom span; SELECT, SELECT and INSERT are present; `db.system=sqlite` |
| `AddCollectionItem_SerilogEvents_ShareTheSpanTraceIdAndTheAppEventNamesTheCustomSpan` | Serilog `@tr` and `TraceId` equal the span TraceId; `Updated collection` has `@sp` equal to the custom span |
| `AddCollectionItem_Rejected_CustomSpanRecordsTheOutcomeAndNoWriteRuns` (3 cases) | `collection_not_found`, `forbidden` and `quote_not_found` outcomes; no INSERT, UPDATE or DELETE span |
| `ConcurrentAddItemRequests_EachTraceHoldsOnlyItsOwnSpansAndLogEvents` | 10 concurrent requests: each trace has only its own collection ID, EF spans and log events |
| `LoginRefreshAndAddItem_EmittedSpanAttributes_ContainNoCredentialsTokensOrParameterValues` | For three **successful** requests (login, refresh, add item), every span tag and span display name is free of the password, access and refresh tokens, signing key, connection string and email; there are no `db.query.parameter.*` or header attributes. It does not inspect `Activity.Events` (where exception events would be recorded) or any failing request |
| `OutboundHttpClientCall_IsTracedAsAChildSpan_WithItsQueryValuesRedacted` | HttpClient call to a local loopback Kestrel endpoint creates a client span that is a child of the current span; the query is redacted; the `traceparent` propagates to the receiver |
| `DevelopmentEnvironment_TestHost_HasNoOtlpEndpointAlthoughAppsettingsSetsOne` | Tests never export, even in the Development environment |
| `BrokenCollector_RequestsStillSucceed_AndTheExporterDidTryToExport` | A collector that drops every connection: the request still returns 201, and the exporter really tried to send |
| `InvalidOtlpEndpoint_StartupFails_WithoutRepeatingTheValue` (3 cases) | Invalid, non-HTTP and user-info endpoints stop startup; the message does not echo the value or the password |

### 6.1 Independent review (Copilot)

- **Verdict:** **APPROVED WITH LIMITATIONS**, with no Critical, High or Medium implementation defects.
- **Two Low findings, both in the documentation, both resolved without code changes:**
  1. **Exception data was overclaimed.** Section 8 said "no exception messages" was verified by tests. It now states what the sensitive-data test inspects (span tags and display names of successful requests) and that exception events and failing requests were not covered.
  2. **Coverage was shown rounded down.** It said 98.40% where 2596/2638 = 98.4079% rounds to 98.41%. Both READMEs now give 98.41% and explain the gate script's round-down.
- **Verification limitations:**
  - **Evidence not seen.** Host policy blocked Copilot from the external evidence folder (`C:\Users\Kavin\thinkschool-evidence\day4-piece5`), so it could not independently check the raw TRX files, coverage reports, Jaeger trace JSON or sanitized Serilog extract.
  - **Nothing run.** Copilot could not verify Git status or run the tests and mutation checks. Its review rests on the source and the documentation; the test, coverage and mutation results are from the local runs described above.
  - **Report not stored.** The review was run outside this working session, and its report is not stored in the repository. The findings above are as Kavin relayed them.
  - **Tests not re-run.** No tests were re-run after these fixes, because only documentation changed.

**What the tests found (actual behaviour):**
- **The EF Core instrumentation still emits the older `db.system`, `db.name` and `db.statement` attribute names.** The span display name is the database name (`main`).
- **.NET 10's `HttpClient` replaces the whole outbound query with `*`** (`/ping?*`), which is stricter than OpenTelemetry's `key=Redacted` format. ASP.NET Core's server span uses `?secret=Redacted`.
- **Several hosts in one test process duplicate EF Core spans.** The EF Core instrumentation subscribes to the process-wide `DiagnosticListener`, so each live test host's TracerProvider adds its own span per command. The tests therefore check that every EF span is inside the custom span, rather than exactly one per command. The real single-host run above shows exactly one span per command.
- **The broken-collector check needed a bounded wait:** the export connection can sit in the listen backlog before the test's accept loop takes it.

## 7. Mutation checks (targeted)

Each mutation was applied alone, the tracing tests were run, and the file was restored.

| Mutation | Detected by |
| --- | --- |
| M1 remove `AddEntityFrameworkCoreInstrumentation()` | nesting test, sensitive-data test |
| M2 remove `AddSource("QuotesApi")` | 5 tests (7 cases) |
| M3 remove `AddHttpClientInstrumentation()` | outbound HttpClient test |
| M4 tag the forbidden outcome as `added` | rejected-outcome test |
| M5 never add the OTLP exporter | broken-collector test |
| M6 factory no longer blanks the endpoint | Development-endpoint test |
| M7 accept endpoints with user information | invalid-endpoint test |

7 of 7 detected.

## 8. Security considerations

- **Verified by tests, for the tested successful requests only.** The sensitive-data test inspects span tags and display names for login, refresh and add item. It found:
  - no request or response header attributes (so no `Authorization`);
  - no SQL parameter values (`db.query.parameter.*`);
  - none of the known secrets.

  Separate tests show the query values redacted, on the server span (`?secret=Redacted`) and on the outbound HttpClient span (`?*`).
- **Exception data is not verified by any test.**
  - **Not covered:** the sensitive-data test does not inspect `Activity.Events`, and it covers no failing request, so exception events on spans are untested.
  - **Not enabled:** the configuration leaves `RecordException` at its default (off), but no test proves that a failing request adds no exception event to the server or EF Core spans.
  - **Custom span:** it records only the exception type (`error.type`) and status Error, never the message; no test checks these tags (section 9).
  - **Not claimed:** comprehensive sanitization of exception data.
- **Could still leak:**
  - **SQL text** could leak a literal if a future query inlines one (the sanitizer is heuristic and in a beta package).
  - **URL paths** could leak if a route ever carries personal data.
  - **Custom tags** could leak if someone adds the owner key, email or a request DTO.

  Tests catch only the values they know about.
- **`peer.service`:** for SQLite, EF Core instrumentation derived `peer.service=Users` from the database file path, a fragment of a local path. For SQL Server it would be the server name.
- **`traceparent` is chosen by the client.** A caller can choose its own TraceId or join an existing trace, so trace IDs are for correlation only, never for authorization.
- **OTLP runs over plain HTTP to localhost.** A real deployment would need TLS and collector authentication; any header secret (for example `OTEL_EXPORTER_OTLP_HEADERS`) would come from a secret store and never from the repository.
- **The Jaeger UI has no login,** so it is published on `127.0.0.1` only.
- **Export is not free.** Spans are recorded and batched on a background thread. A failed export drops the batch rather than slowing requests, but recording and exporting still cost CPU, memory and network. This was not measured.

## 9. Known limitations

- **EF Core instrumentation is prerelease** (1.20.2-beta.1, the only kind ever published) and uses the older `db.*` semantic conventions. It is pinned exactly.
- **Every request is recorded** (the default parent-based, always-on sampler). Production would need a sampling decision.
- **Startup migrations** produce EF Core spans with no request parent.
- **The custom span's error path** (`error.type` and status Error) runs in existing concurrency tests, but no test checks its tags.
- **Export failures** are reported only through the exporter's EventSource, not through Serilog.
- **Traces only:** no metrics, and no OpenTelemetry log export (Serilog stays the log pipeline).
- **Jaeger stores traces in memory,** so they are lost when the container stops.

## 10. Verification commands

```bash
dotnet restore QuotesApi.slnx
dotnet build QuotesApi.slnx --configuration Release --no-restore
dotnet test QuotesApi.slnx --configuration Release --no-build \
  --logger "trx;LogFilePrefix=test-results" --results-directory TestResults \
  --blame-hang-timeout 5m --blame-hang-dump-type none
dotnet test QuotesApi/Quotes.Tests.Integration --configuration Release --filter "FullyQualifiedName~TracingTests"
dotnet list QuotesApi/QuotesApi.csproj package --vulnerable --include-transitive
```

## 11. Reflection

### What did you learn this session?

- **Tracing built on top of the correlation already there.** ASP.NET Core's `Activity` already gave Serilog a W3C TraceId. OpenTelemetry records that same Activity as a span, so logs and traces match without any new ID.
- **Process-wide listeners matter in tests.** ActivitySource and DiagnosticListener subscriptions are global, so parallel test hosts see each other's spans, and EF Core's DiagnosticListener-based instrumentation even duplicates spans. Selecting spans by a per-test TraceId keeps the tests isolated.
- **Verify the emitted attributes, not the documentation.** The tests and the real trace showed the actual attribute names (`db.statement`, not `db.query.text`) and the actual redaction (`?*` from .NET 10's HttpClient).
- **A version choice can be compatible and still a trade-off.** 1.21.0 works on .NET 10, but it ships its own copy of a runtime assembly.

### What would break this?

- **Removing an instrumentation or the `AddSource("QuotesApi")` call:** the spans disappear, and the mutation checks show the tests fail.
- **Starting the custom span somewhere other than around the whole workflow** (or not disposing it): the EF Core spans would no longer nest under it.
- **Turning on parameter capture** (`OTEL_DOTNET_EXPERIMENTAL_EFCORE_ENABLE_TRACE_DB_QUERY_PARAMETERS`), the URL-query redaction opt-outs, or `RecordException`: values, tokens or exception messages would reach the collector.
- **Adding the owner key, email or a request body to a span tag.**
- **Removing the factory's endpoint override:** tests running in Development would try to export to `localhost:4317`.
- **Publishing the Jaeger ports on `0.0.0.0`:** the unauthenticated UI and OTLP receiver would be reachable from the network.
