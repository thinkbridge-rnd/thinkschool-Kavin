# Day 4 Piece 6 - Azure Application Insights

**Evidence status.** Every figure below is **local** (Windows 11, Docker Desktop, .NET 10, 2026-12-10). The telemetry is **real**: it was exported from a local Development run to the Application Insights resource created in Phase 2B. **Update (Day 4 Piece 7 review):** this piece was merged through PR #19 (merge commit `6b5b713`), and GitHub CI run #40 succeeded with all three required jobs (reported by Kavin). The CI run's exact test counts and coverage were not read, so the test and coverage figures here remain local results. Alert firing and email delivery were not verified.

## Mentor note

- **Setup:** `UseAzureMonitor()` from `Azure.Monitor.OpenTelemetry.AspNetCore` 1.6.0 is added to the existing OpenTelemetry registration. Traces, metrics and logs reach Application Insights, and the Jaeger (OTLP) export from Piece 5 keeps working.
- **Secret:** the connection string is never configuration. At startup one Key Vault secret is read by name with `SecretClient.GetSecret` (no listing). It is signed in with `az login` in Development and kept only in memory. The developer's role is *Key Vault Secrets User* on **that secret only**; listing the vault returned `Forbidden`.
- **Off by default:** `ApplicationInsights:Enabled` is `false` in `appsettings.json`, so development, tests and CI need no Azure access.
- **Real run:** 17 synthetic requests are in Application Insights. The add-item request (operation `e0275b81948fb6e70fdf88689b4b452d`) shows the request, the custom `collections.add_item` span, 4 SQLite dependencies and its Serilog trace records. The same span IDs appear in Jaeger and in Serilog `@sp`.
- **Alert:** the real operation name is **`POST /api/quotes/`** (with a trailing slash). A Sev 2 email log alert on its average response time (> 500 ms over 5 minutes) was created in Phase 2D; firing not verified.
- **Tests (local, Release):**
  - 599 passed, 0 failed, 0 skipped: 580 existing and 19 new.
  - Line coverage is 98.30%; the 70% gate is unchanged.
  - 7 of 7 targeted mutations were detected.

## 1. Requirements and status

| Requirement | Status |
| --- | --- |
| Create the Application Insights resource | Done in Phase 2B: `appi-quotesapi-dev-cin`, workspace-based (section 2) |
| Integrate Azure Monitor with OpenTelemetry | Done: `UseAzureMonitor()` (section 3) |
| Export logs, metrics and traces | Done and verified with real data (section 7) |
| Read the connection string from Key Vault, never hardcode it | Done: one secret, read directly; nothing in the repository (section 4) |
| KQL for the slowest 10 requests in the last hour | Done, with the actual result (section 6) |
| Alert: average `POST /api/quotes` response time above 500 ms in 5 minutes, with email | Done in Phase 2D: log search alert plus email action group, Sev 2, read back from Azure (section 10). Firing not verified |
| Real evidence | `evidence/` (sanitized query output) and section 7 |

## 2. Azure resources (created in Phase 2B, Central India)

| Resource | Name | Notes |
| --- | --- | --- |
| Resource group | `rg-quotesapi-dev-cin` | Tagged `project=thinkschool`, so later assessments can reuse it |
| Log Analytics workspace | `log-quotesapi-dev-cin` | Pay-as-you-go, 30-day retention, **daily cap 0.1 GB** |
| Application Insights | `appi-quotesapi-dev-cin` | Workspace-based |
| Key Vault | `kv-quotesapi-kavin-d4` | Standard, RBAC permission model, 7-day soft delete |
| Secret | `appinsights-connection-string` | Copied directly from Application Insights into the vault; never printed |
| Role assignment | Key Vault Secrets User | Scoped to that one secret. The temporary vault-level Secrets Officer role used to create it was removed |

**Least privilege, checked live:** with only the secret-scoped role, `az keyvault secret show` for that secret succeeded and `az keyvault secret list` returned `(Forbidden) Caller is not authorized to perform action on resource.`

## 3. Azure Monitor setup

### 3.1 Packages (exact versions, verified on nuget.org; no new vulnerabilities)

| Package | Version | Why |
| --- | --- | --- |
| `Azure.Monitor.OpenTelemetry.AspNetCore` | 1.6.0 | `UseAzureMonitor()`. Its OpenTelemetry dependencies are minimums (1.15.x), so the app stays on OpenTelemetry 1.20.1 |
| `Azure.Security.KeyVault.Secrets` | 4.12.0 | `SecretClient` |
| `Azure.Identity` | 1.21.0 | `AzureCliCredential`, `ManagedIdentityCredential`. It also brings the MSAL broker packages |

`dotnet list package --vulnerable --include-transitive` reports only `Microsoft.Bcl.Cryptography` 10.0.2 (NU1903), which is already on `main` through JwtBearer and SqlClient.

### 3.2 Registration order (`QuotesApi/Program.cs`, excerpt)

```csharp
builder.Services.AddSerilogLogging();
builder.Services.AddOpenTelemetryTracing(builder.Configuration);
builder.Services.AddAzureMonitorExport(builder.Configuration, builder.Environment);
```

### 3.3 Azure Monitor (`QuotesApi/Extensions/AzureMonitorExtensions.cs`, excerpt)

```csharp
public static IServiceCollection AddAzureMonitorExport(
    this IServiceCollection services,
    IConfiguration configuration,
    IHostEnvironment environment)
{
    if (!configuration.GetValue<bool>(EnabledSetting))
        return services;

    var settings = ReadSettings(configuration);

    // A service, so the integration tests can replace it and never call Azure.
    services.AddSingleton(_ => new SecretClient(
        settings.KeyVaultUri,
        CreateCredential(environment),
        new SecretClientOptions
        {
            Retry = { MaxRetries = KeyVaultMaxRetries, NetworkTimeout = KeyVaultNetworkTimeout }
        }));

    // Adds the Azure Monitor exporters to the same providers that AddOpenTelemetryTracing
    // and AddSerilogLogging use, plus its own ASP.NET Core, HttpClient and SqlClient
    // instrumentation. The sampler it installs applies to every exporter, Jaeger included.
    services.AddOpenTelemetry().UseAzureMonitor();

    // The distro's SqlClient instrumentation cannot be switched off, so on SQL Server every
    // command would be traced twice: an EF Core span with a SqlClient span inside it. EF
    // Core's spans skip SQL Server while Azure Monitor is on; SQLite (which SqlClient never
    // sees) keeps them. The SqlClient span carries no statement text, so on SQL Server
    // neither Jaeger nor Application Insights then shows the SQL.
    services.Configure<EntityFrameworkInstrumentationOptions>(options =>
        options.Filter = (providerName, _) => providerName != SqlServerEfCoreProvider);

    // Registered after UseAzureMonitor, so these values win over its defaults, over an
    // "AzureMonitor" configuration section and over APPLICATIONINSIGHTS_CONNECTION_STRING.
    // Runs when the telemetry providers are first built, during host startup.
    services.AddOptions<AzureMonitorOptions>()
        .Configure<SecretClient>((options, secrets) =>
        {
            options.ConnectionString = ReadConnectionString(secrets, settings);

            // TracesPerSecond wins over SamplingRatio when both are set. Null turns the
            // distro's default rate limit (5 traces/s) off, so the ratio alone decides.
            options.SamplingRatio = settings.SamplingRatio;
            options.TracesPerSecond = settings.TracesPerSecond;

            // Not needed here. Live Metrics keeps a second connection open, and offline
            // storage would write unsent telemetry to the user profile on disk.
            options.EnableLiveMetrics = false;
            options.DisableOfflineStorage = true;
        });

    return services;
}
```

### 3.4 Serilog into the OpenTelemetry log pipeline (`QuotesApi/Extensions/LoggingExtensions.cs`, excerpt)

```csharp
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
```

- **Duplicate console output:** none. The framework's console provider is removed, so Serilog's console sink is the only console writer.
- **Recursive logging:** none. The exporters report their own problems through EventSource, not `ILogger`. A run with real export produced no self-generated log records (section 7.3 lists every category).
- **Provider order:** checked by a test. With Azure Monitor on, `OpenTelemetryLoggerProvider` is the only `ILoggerProvider`; with it off there are none.

## 4. Secure Key Vault connection (`AzureMonitorExtensions.cs`, excerpt)

```csharp
// Development: the developer's own `az login`. Anywhere else: the host's system-assigned
// managed identity. Not DefaultAzureCredential, whose chain would also try environment
// variables and other sign-ins, so the identity used would depend on the machine.
private static TokenCredential CreateCredential(IHostEnvironment environment) =>
    environment.IsDevelopment()
        ? new AzureCliCredential()
        : new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned);

// One secret, read by name. Listing the vault (as AddAzureKeyVault does) would need read
// access to every secret in it; this needs Key Vault Secrets User on this secret only.
private static string ReadConnectionString(SecretClient secrets, AzureMonitorSettings settings)
{
    KeyVaultSecret secret;
    try
    {
        // Synchronous on purpose: options callbacks cannot be async, and this is the
        // SDK's own synchronous method, not a block on a Task.
        secret = secrets.GetSecret(settings.SecretName).Value;
    }
    catch (Exception exception) when (exception is RequestFailedException or AuthenticationFailedException)
    {
        // The inner exception carries Azure's status and error code, never the value.
        throw new InvalidOperationException(
            $"Azure Monitor is enabled, but secret '{settings.SecretName}' could not be read from Key Vault " +
            $"'{settings.KeyVaultUri.Host}'. Check the sign-in (az login in Development) and the " +
            "Key Vault Secrets User role on that secret.",
            exception);
    }

    // The message never repeats the value. Checked here because the distro's own parser
    // error quotes any segment without "=" (it takes it for a keyword), which can be a
    // piece of the secret. Once every segment is key=value, its errors name only keys.
    if (!IsConnectionStringShaped(secret.Value))
    {
        throw new InvalidOperationException(
            $"Key Vault secret '{settings.SecretName}' is not an Application Insights connection string.");
    }

    return secret.Value;
}

private static bool IsConnectionStringShaped(string? value) =>
    !string.IsNullOrWhiteSpace(value)
    && value.Contains("InstrumentationKey=", StringComparison.OrdinalIgnoreCase)
    && value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .All(segment => segment.IndexOf('=') > 0);
```

- **Why not `AddAzureKeyVault`:** it lists every secret in the vault and loads them into configuration, so the identity needs list and read rights on the whole vault. A configuration filter is not an authorization boundary.
- **Credential:** `AzureCliCredential` in Development and a system-assigned managed identity anywhere else. `DefaultAzureCredential` is not used, so the identity in use does not depend on the machine.
- **Failure:** startup stops with a message naming the secret and the vault host, never the value. Retries and the network timeout are bounded (2 retries, 10 s).
- **Shape check:** the secret must look like a connection string *before* the distro parses it. Without that check, the distro's parser error quotes any segment that has no `=` (mutation M6 showed the value appearing in the exception).

## 5. Configuration (local)

Only non-secret values go in .NET user-secrets:

```bash
az login                                    # browser sign-in; the API uses this through AzureCliCredential
cd QuotesApi
dotnet user-secrets set "ApplicationInsights:Enabled" "true"
dotnet user-secrets set "ApplicationInsights:KeyVaultUri" "https://kv-quotesapi-kavin-d4.vault.azure.net/"
dotnet run --launch-profile http            # az must be on PATH for AzureCliCredential
```

| Setting | Default (`appsettings.json`) | Meaning |
| --- | --- | --- |
| `ApplicationInsights:Enabled` | `false` | Nothing Azure-related is registered unless this is `true` |
| `ApplicationInsights:KeyVaultUri` | `""` | Required when enabled; must be https without user information |
| `ApplicationInsights:ConnectionStringSecretName` | `appinsights-connection-string` | The single secret that is read |
| `ApplicationInsights:SamplingRatio` | `1.0` | 0 to 1 |
| `ApplicationInsights:TracesPerSecond` | not set | Rate limit; wins over the ratio when set |

The section is deliberately not called `AzureMonitor`: the distro binds that section to its own options, so a connection string placed there would bypass Key Vault. After the evidence run, `ApplicationInsights:Enabled` was set back to `false` locally.

## 6. KQL: the slowest 10 requests in the last hour

```kusto
requests
| where timestamp > ago(1h)
| top 10 by duration desc
| project timestamp, name, resultCode, success, duration, operation_Id, cloud_RoleName
```

Actual result (run through the Application Insights query API, 2026-12-10 17:17 IST; [evidence/01-slowest-10-requests-last-hour.txt](evidence/01-slowest-10-requests-last-hour.txt)):

| timestamp (UTC) | name | resultCode | duration (ms) | operation_Id |
| --- | --- | --- | --- | --- |
| 11:46:52.726 | POST /api/auth/login | 200 | 641.72 | 530d6a59084f418fd75bbad72363261d |
| 11:47:14.677 | POST /api/auth/login | 200 | 249.48 | d88178419660b5055b5c5aa7152d0b49 |
| 11:47:15.206 | POST /api/collections/{id:int}/items | 200 | 101.23 | e0275b81948fb6e70fdf88689b4b452d |
| 11:47:15.003 | POST /api/quotes/ | 201 | 58.36 | 073675df617b949345942fa2e43c291b |
| 11:47:15.161 | POST /api/collections/ | 201 | 25.38 | acb422e554ab0bda268ef07bb7eb3416 |
| 11:46:53.646 | GET /api/quotes/{id:int} | 404 | 12.08 | b4f25b1743de3d51ff34cb788bd0a17a |
| 11:46:53.456 | POST /api/quotes/ | 401 | 9.04 | 1ef6d8b2c1b8013813be7726e7cef017 |
| 11:47:15.094 | POST /api/quotes/ | 201 | 4.70 | 7ca22e4e3ac676c32a4be8b360c64d18 |
| 11:47:15.118 | POST /api/quotes/ | 201 | 4.21 | bb5e0e64a708b5c2a97ad15f24fe37a3 |
| 11:46:53.612 | GET /api/quotes/ | 200 | 2.72 | 60314671383d07cb0601131cad81762c |

Login is slowest because BCrypt is deliberately slow. The 401 rows come from the first traffic attempt, which read the token from the wrong JSON field (`accessToken` instead of `access_token`). They are real requests and are kept as they are.

The same query against the Log Analytics workspace uses the workspace table names:

```kusto
AppRequests
| where TimeGenerated > ago(1h)
| top 10 by DurationMs desc
| project TimeGenerated, Name, ResultCode, Success, DurationMs, OperationId, AppRoleName
```

## 7. Actual telemetry (Development run, synthetic data)

**Traffic:** 17 requests between 11:46:34 and 11:47:15 UTC:

- 1 readiness probe;
- 8 in a first attempt, with the wrong token field;
- 8 in an authenticated pass: login, 3 quotes, 1 read, 1 collection, 1 add-item, 1 not-found.

Every request carried its own `traceparent`.

### 7.1 What arrived (since 11:00 UTC; [evidence/13-ingested-volume.txt](evidence/13-ingested-volume.txt))

| Table | Items | Source |
| --- | --- | --- |
| `requests` | 17 | ASP.NET Core server spans |
| `dependencies` | 18 | 17 SQLite (EF Core) and 1 InProc `collections.add_item` (the custom ActivitySource span) |
| `traces` | 145 | Serilog events forwarded through `writeToProviders` |
| `customMetrics` | 56 | OpenTelemetry metrics, such as `http.server.request.duration` and `http.client.request.duration` |
| `performanceCounters` | 15 | Distro performance counters |

Standard metrics (`az monitor metrics list`): `requests/count` = 17 and `dependencies/count` = 18 ([evidence/10-standard-metrics.txt](evidence/10-standard-metrics.txt)).

### 7.2 One operation across Application Insights, Jaeger and Serilog

Operation `e0275b81948fb6e70fdf88689b4b452d` (`POST /api/collections/1/items`) is shown below. The full output is in [evidence/03-add-item-operation.txt](evidence/03-add-item-operation.txt) and [evidence/08-jaeger-trace.txt](evidence/08-jaeger-trace.txt).

| Span | Application Insights `id` | Jaeger `spanId` | Duration (AI / Jaeger) |
| --- | --- | --- | --- |
| request `POST /api/collections/{id:int}/items` | 3e97b0d66ed50604 | 3e97b0d66ed50604 | 101.2274 / 101.227 ms |
| dependency `collections.add_item` (InProc) | 7b99033de9850633 | 7b99033de9850633 | 95.8889 / 95.889 ms |
| dependency `main` (sqlite) x4 | 38fe66533dcf49ce, 6940e8f5b42c813d, 5ba3c1939302955b, a8fc91be6aad0342 | same 4 IDs | 0.29 to 0.46 ms |

- **Serilog:** the console log has 30 events with `@tr=e0275b81948fb6e70fdf88689b4b452d`, and their `@sp` values are exactly the 6 span IDs above.
- **Application Insights:** the same events are `traces` rows whose `operation_ParentId` is the span that was active, for example "Updated collection 1" under `7b99033de9850633`.

### 7.3 Serilog trace records by category ([evidence/06-serilog-traces-per-operation.txt](evidence/06-serilog-traces-per-operation.txt), queried when 133 had arrived)

| Category | Records | With operation |
| --- | --- | --- |
| Microsoft.EntityFrameworkCore.Database.Command | 112 | 112 |
| Serilog.AspNetCore.RequestLoggingMiddleware | 16 | 16 |
| QuotesApi.Repositories.QuoteRepository | 3 | 3 |
| QuotesApi.Repositories.CollectionRepository | 2 | 2 |

### 7.4 Secret scan (searched locally, kept outside the repository)

The 180 `requests`, `dependencies`, `traces` and `exceptions` items from the run (not all 251 telemetry records: `customMetrics` and `performanceCounters` were not scanned) and the console log were downloaded and searched on this machine:

| Searched for | Telemetry | Console log |
| --- | --- | --- |
| `InstrumentationKey=` | 0 | 0 |
| `Bearer ` | 0 | 0 |
| JWT (`eyJ…`) | 0 | 0 |
| The seed user's email | 0 | not searched |
| The JWT signing key | 0 | not searched |

The only `password` matches are the SQL column name `PasswordHash`; parameter values are logged as `?`.

## 8. Sampling

- **This demo:** `SamplingRatio = 1.0` and `TracesPerSecond = null`.
- **Distro default:** a rate limit of 5 traces per second. In a prototype with 40 requests, only 1 was kept.
- **Jaeger is affected too:** the distro installs one sampler for the whole TracerProvider, so it decides for the OTLP (Jaeger) export as well. The test `Requests_EnabledWithOtlp_EveryTraceRecordedOnceAndOtlpStillExports` sends 20 requests and requires all 20 traces. Mutation M2, which restored the default rate limit, made it fail.
- **Production:** set `ApplicationInsights:SamplingRatio` (for example `0.1`) or `ApplicationInsights:TracesPerSecond` to bound ingestion cost. The sampled-out share is lost for Jaeger as well.

## 9. Duplicate instrumentation

| Instrumentation | Added by | Result (tests) |
| --- | --- | --- |
| ASP.NET Core | API and distro | 1 server span per request; on .NET 10 both only subscribe to the framework's ActivitySource |
| HttpClient | API and distro | 1 client span per call |
| EF Core | API | SQLite: 1 span per command |
| SqlClient | Distro only; it cannot be switched off | Measured on SQL Server 2022: EF Core span plus a SqlClient span *inside* it, the same command twice |

**Fix:** while Azure Monitor is on, the EF Core instrumentation skips the `Microsoft.EntityFrameworkCore.SqlServer` provider (its public `Filter` option). On SQL Server the SqlClient span is then the only one. Trade-off: the SqlClient span has no statement text, so with Azure Monitor on, SQL Server statements are visible in neither Jaeger nor Application Insights. SQLite keeps its EF Core spans with statements.

The SQL Server tests run in a non-parallel collection, because other live test hosts would add spans of their own.

## 10. Alert (created in Phase 2D)

**Verified operation name:** `POST /api/quotes/` ([evidence/02-operation-names.txt](evidence/02-operation-names.txt)). The trailing slash comes from the endpoint's `"/"` template inside the `/api/quotes` route group.

**Why not a free metric alert:** the standard metric "Server response time" (`requests/duration`) has no operation-name dimension, so it cannot be limited to one endpoint.

**Deployed configuration** (read back from Azure; [evidence/14-alert-configuration.txt](evidence/14-alert-configuration.txt)):

| Setting | Value |
| --- | --- |
| Alert rule | `alert-quotesapi-post-quotes-latency` (log search alert, `scheduledQueryRules`, Central India), enabled |
| Scope | Application Insights `appi-quotesapi-dev-cin`, so the classic `requests` schema applies (not `AppRequests`) |
| Condition | Number of result rows > 0, so it fires when the query returns a row |
| Window and frequency | 5 minutes and 5 minutes; 1 of 1 failing periods; auto-resolve on |
| Severity | Sev 2 |
| Action group | `ag-quotesapi-dev` (global): one email receiver, no SMS or webhook |

```kusto
requests
| where timestamp > ago(5m)
| where name == "POST /api/quotes/"
| summarize AverageResponseTimeMs = avg(duration)
| where AverageResponseTimeMs > 500
```

- **Firing:** Alert firing and email delivery were not verified. No slow traffic was generated, and no artificial delay was added.
- **Cost:** $1.50 per month list price (5-minute log alert, Central India; checked through the Retail Prices API before creation), paid from trial credit. The first 1,000 emails a month are free.
- **Subscription:** the Free Trial spending limit stayed On.

**Cleanup** (stops the alert charge and keeps the reusable resources):

```bash
az monitor scheduled-query delete -g rg-quotesapi-dev-cin -n alert-quotesapi-post-quotes-latency
az monitor action-group delete -g rg-quotesapi-dev-cin -n ag-quotesapi-dev
# Everything (end of the programme): az group delete -n rg-quotesapi-dev-cin,
# then az keyvault purge -n kv-quotesapi-kavin-d4 (soft-deleted vaults keep the name for 7 days)
```

## 11. Tests and coverage (local, Release, Docker)

Commands mirror CI (`dotnet build --no-incremental`, each project with `--collect:"XPlat Code Coverage"`, `check_trx.py`, ReportGenerator 5.6.3, `check_coverage.py 70`).

| Project | Before | After | Wall time |
| --- | --- | --- | --- |
| Quotes.Tests.Unit | 185 | 185 | 6 s |
| Tests.Domain | 29 | 29 | 6 s |
| Quotes.Tests.Integration (SQLite) | 349 | 366 (+17) | 22 s |
| Quotes.Tests.SqlServer (SQL Server 2022) | 17 | 19 (+2) | 51 s |
| **Total** | **580** | **599**, 0 failed, 0 skipped | 90 s including build |

- **Coverage:** QuotesApi line coverage **98.30%** (2666 of 2712); branch coverage 95.7% (314 of 328). The 70% gate passed.
- **Uncovered lines in `AzureMonitorExtensions`:** the real credential and `SecretClient` construction, which tests replace on purpose. The real run exercised them.
- **Coverage before:** 98.41% (Piece 5).
- **`[GeneratedRegex]` removed:** it was replaced by a plain character check. Its generated file listed the same lines under several nested classes, so the strict gate rejected the merged totals as inconsistent.

**New tests:**

| Test | Checks |
| --- | --- |
| `Startup_EnabledIsNotTrue_NeverReadsTheSecretAndHasNoLoggerProviders` | Off by default: no secret read, no logger providers, Serilog still logs |
| `Startup_Enabled_ReadsOnlyTheNamedSecretAndUsesFullSamplingByDefault` | One read, by name (the fake fails any listing); options; OpenTelemetry is the only provider |
| `Startup_SamplingConfigured_PassesBothValuesToAzureMonitor` | Configurable sampling |
| `Startup_SecretCannotBeUsed_FailsNamingTheSecretButNeverItsValue` (5 cases) | 403, no sign-in, wrong value, segment without `=`, blank |
| `Startup_InvalidSetting_FailsNamingTheSettingBeforeReadingTheSecret` (7 cases) | URI, secret name, sampling validation; no password echo |
| `CreateQuote_Enabled_EachSerilogEventReachesOpenTelemetryOnceWithTheRequestSpan` | Serilog forwarding: same count, no duplicates, the request span ID |
| `Requests_EnabledWithOtlp_EveryTraceRecordedOnceAndOtlpStillExports` | Full sampling, no duplicate server or HttpClient spans, and an OTLP export attempt (a connection to a stub collector). Successful delivery to Jaeger is shown separately by the real run (section 7.2) |
| `CreateQuote_AzureMonitorOff_OneEfCoreSpanPerCommandWithItsStatement` (SQL Server) | Unchanged behaviour when off |
| `CreateQuote_AzureMonitorOn_OneSqlClientSpanPerCommandAndNoEfCoreDuplicate` (SQL Server) | Duplicate fix |

Tests never contact Azure:

- A `FakeSecretClient` replaces Key Vault.
- The connection string points at a closed loopback port.
- Statsbeat is switched off for the test process.
- A factory guard refuses to enable Azure Monitor without the fake.

### 11.1 Independent review (Copilot)

**Verdict: APPROVED WITH LIMITATIONS.** The external test artifacts, the provenance of the live Azure telemetry, the mutation results and the exact Git diff were not independently verified. Three documentation findings were corrected: the scope of the secret scan, what the OTLP test proves, and the ingestion size units.

### 11.2 Mutation checks (targeted)

| # | Mutation | Result |
| --- | --- | --- |
| M1 | Remove the EF Core SQL Server filter | Detected (SQL Server duplicate test) |
| M2 | Keep the distro's default rate limit | Detected (2 tests) |
| M3 | Remove `ClearProviders` | Detected (2 tests) |
| M4 | `writeToProviders: false` | Detected (forwarding test) |
| M5 | Register `AddSerilogLogging` after `AddAzureMonitorExport` | Detected (2 tests) |
| M6 | Remove the connection-string shape check | Detected; the distro's error then contained the secret value |
| M7 | Accept segments without `=` | Detected (`segment-without-equals` case) |

## 12. Security and cost

- **Never stored:** the connection string is not in the repository, in configuration files, in user-secrets, in logs or in the evidence. The only `ApplicationInsights` values in user-secrets are `Enabled` and the vault URI.
- **Least privilege:** the developer's role is limited to one secret; listing returns 403. A subscription Owner can always grant more access, so the meaningful boundary is the runtime identity (a managed identity in production, not deployed here).
- **Local storage off:** Live Metrics is off. Offline storage is off, so unsent telemetry is never written to the user profile; the cost is that telemetry is lost when ingestion is unreachable.
- **Privacy, Development only:** Development logs EF Core commands at Debug. Some of those records ("Closing data reader … on server '<path>'") and the "Content root path" startup message include the local file path, which contains the Windows user name. Parameter values are masked. Production uses the Warning level from `appsettings.json`.
- **Cost:**
  - Total ingestion for this run was **258,977 bytes, about 0.247 MiB or 0.259 MB** (sum of `_BilledSize`), against 5 GB a month free.
  - The workspace has a 0.1 GB daily cap.
  - The log alert costs $1.50 per month while it exists (trial credit).
  - The Free Trial spending limit is unchanged.
- **Statsbeat:** the exporter reports SDK usage to Microsoft. It is disabled in tests; the local run left it at its default.

## 13. Known limitations

- No Portal screenshots are included. The evidence is real query output through the Application Insights API, sanitized (machine and user names masked).
- Alert firing and email delivery were not verified; no slow traffic was generated.
- The managed-identity path is untested; there is no hosting.
- Forwarded Serilog messages render strings in quotes (for example `HTTP "POST" "/api/collections/1/items"`), because Serilog's provider bridge renders the message the way Serilog does.
- The local run used SQLite. SQL Server behaviour is verified by the SQL Server tests only.

## 14. Verification commands

```bash
dotnet restore QuotesApi.slnx
dotnet build QuotesApi.slnx --configuration Release --no-restore
dotnet test QuotesApi.slnx --configuration Release --no-build \
  --logger "trx;LogFilePrefix=test-results" --results-directory TestResults \
  --blame-hang-timeout 5m --blame-hang-dump-type none
# Focused
dotnet test QuotesApi/Quotes.Tests.Integration -c Release --filter "FullyQualifiedName~AzureMonitorTests"
dotnet test QuotesApi/Quotes.Tests.SqlServer -c Release --filter "FullyQualifiedName~SqlServerTelemetryTests"
```

## 15. Reflection

### What did I learn?

- A distro's defaults are decisions. Rate-limited sampling, extra SqlClient instrumentation and offline storage all changed behaviour that Piece 5 depended on, and only measurement showed it.
- Least privilege comes from where a role is scoped, not from a configuration filter.
- An exception message can leak a secret: the distro's parser quoted the bad segment.

### What would break this?

- **Sampling:** lowering `SamplingRatio` also thins out Jaeger.
- **Registration order:** moving `AddSerilogLogging` after `AddAzureMonitorExport` removes the OpenTelemetry logger provider and silently stops log export. Tests catch it.
- **Distro upgrade:** a distro version that renames its SqlClient source or adds EF Core instrumentation would bring duplicates back. Tests catch it.
- **Expired sign-in:** an expired `az login` or a removed role makes startup fail, by design.
- **Free Trial end (2027-01-08):** the resources are disabled.
