# Day 5 Piece 2: Container image from `dotnet publish` (no Dockerfile)

## 1. Objective

Build a runnable Linux x64 container image of QuotesApi with the .NET 10 SDK's built-in container support, `dotnet publish --os linux --arch x64 /t:PublishContainer`, and prove it runs the real API. No Dockerfile is used.

## 2. Container properties in `QuotesApi/QuotesApi.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk.Web" TreatAsLocalProperty="RuntimeIdentifier">
...
  <PropertyGroup>
    <ContainerRepository>quotes-api</ContainerRepository>
    <ContainerImageTag>0.1.0</ContainerImageTag>
    <ContainerVersion>$(ContainerImageTag)</ContainerVersion>
    <ContainerBaseImage>mcr.microsoft.com/dotnet/aspnet:10.0-alpine</ContainerBaseImage>
  </PropertyGroup>

  <PropertyGroup Condition="'$(RuntimeIdentifier)' == 'linux-x64' and $(ContainerBaseImage.Contains('alpine')) and $([System.Environment]::CommandLine.IndexOf('PublishContainer', System.StringComparison.OrdinalIgnoreCase)) &gt;= 0">
    <RuntimeIdentifier>linux-musl-x64</RuntimeIdentifier>
  </PropertyGroup>

  <Target Name="_QuotesApiGuardAlpineRuntime" BeforeTargets="PublishContainer"
          Condition="$(ContainerBaseImage.Contains('alpine')) and '$(RuntimeIdentifier)' != '' and !$(RuntimeIdentifier.Contains('musl'))">
    <Error Code="QUOTES001" Text="... Publish with -r linux-musl-x64." />
  </Target>
```

Three differences from the assessment text, each with evidence:

1. **`ContainerRepository` instead of `ContainerImageName`.** SDK 10.0.404 reports `warning CONTAINER003: The property 'ContainerImageName' was set but is obsolete - please use 'ContainerRepository' instead` (`evidence/01a-publish-with-ContainerImageName-warning.txt`). The image name is still exactly `quotes-api`.
2. **The musl runtime identifier.** This is the only change that affects how the app works. See section 11.
3. **A `/health` endpoint was added.** See section 7.

**The musl override applies only to container publishing.** My first version of the override also switched an ordinary `dotnet publish -r linux-x64` to `linux-musl-x64`, because `ContainerBaseImage` is always set. I found this by testing it and added a third condition: the process command line must contain `PublishContainer` (compared case-insensitively, as MSBuild target names are). After the change:

- `dotnet publish -c Release -r linux-x64 --self-contained false` stays `linux-x64` (`evidence/17a-…`).
- The exact assessment command publishes `linux-musl-x64` (`evidence/17b-…`).
- Plain `dotnet build` and the tests set no runtime identifier, so they never matched the condition.

**Why the command line.** I looked for a supported alternative in the SDK's container targets (`Microsoft.NET.Build.Containers.targets`). MSBuild exposes no property that says which target was requested. `ContainerRuntimeIdentifier` only selects the base image variant; it does not change which native assets `dotnet publish` copies, so it cannot fix the SQLite crash. A project-level `RuntimeIdentifier` would also change ordinary builds. So the command-line condition stays, with a safety net.

**Fail-fast guard.** If the override cannot apply (the container target started in a way the command line does not show), the `_QuotesApiGuardAlpineRuntime` target stops the publish with `error QUOTES001` instead of producing an image that crashes on startup. I tested it by hiding the target name in a response file (`evidence/17c-…` and `17d-…`): exit code 1 with the QUOTES001 message. Setting `-p:PublishContainer=true` alone does not start the container target in SDK 10.0.404 (nothing is built), so it is not a way around the override.

**`TreatAsLocalProperty="RuntimeIdentifier"`.** It lets the project file override the command-line `RuntimeIdentifier`, normally a read-only global property. Effects: the override is local to this project's evaluation, and QuotesApi has no project references that would inherit it. Anyone who passes `-r linux-x64` together with the container target gets musl, by design. Ordinary `-r linux-x64` publishes are unchanged (`17a`).

**Image version label.** `ContainerVersion` is set to `$(ContainerImageTag)`, so `org.opencontainers.image.version` equals `0.1.0` (verified with `docker image inspect`). The assembly and package version are not changed.

## 3. Publish command and output

**Evidence files.** `01` to `14` were captured from the first build of the image (ID `2b150f2a…`, before the review changes in this document). The final image (ID `353b455f…`) is covered by `17a` to `17d`, `20` to `28` (port 8081 run) and `29` to `37` (port 8080 run), plus the three screenshots. Both builds used the same command; the final run is `evidence/17b-final-exact-command-container-publish-musl.txt`.

Run from `QuotesApi/` (`evidence/01-dotnet-publish.txt` and `17b`, exit code 0):

```text
dotnet publish --os linux --arch x64 /t:PublishContainer

  Determining projects to restore...
  Restored ...\QuotesApi\QuotesApi.csproj (in 5 sec).
  QuotesApi -> ...\QuotesApi\bin\Release\net10.0\linux-musl-x64\QuotesApi.dll
  QuotesApi -> ...\QuotesApi\bin\Release\net10.0\linux-musl-x64\publish\
  Building image 'quotes-api' with tags '0.1.0' on top of base image 'mcr.microsoft.com/dotnet/aspnet:10.0-alpine'.
  Pushed image 'quotes-api:0.1.0' to local registry via 'docker'.
```

> In Git Bash, MSYS rewrites `/t:PublishContainer` into a file path (`MSB1009: Project file does not exist`). I ran the same command with `MSYS_NO_PATHCONV=1`. PowerShell and cmd need nothing extra. The output above is the final successful run.

## 4. Image inspection

From `evidence/28-final-image-inspect.json` (final image). The first build is in `02` and `03`.

| Property | Value |
|---|---|
| Name and tag | `quotes-api:0.1.0` |
| Image ID | `sha256:353b455f8c4c7c64ab3f504d0f00d3bb594211a2ef819d4dbf1178e96e003291` (first build: `2b150f2a…`) |
| Size | 266,527,446 bytes (about 267 MB uncompressed). Docker Desktop's `docker images` shows a disk usage of about 267 MB and a smaller compressed content size. |
| Version label | `org.opencontainers.image.version=0.1.0` |
| OS / architecture | `linux` / `amd64` |
| Runtime user | `1654` (the base image's non-root `app` user) |
| Entrypoint | `["dotnet", "/app/QuotesApi.dll"]` |
| Working directory | `/app/` |
| Exposed ports | `8080/tcp` |
| Base image | `mcr.microsoft.com/dotnet/aspnet:10.0-alpine` (digest `sha256:01d37ca8bf9b6ab06a807f924bc1cd4fc3e2c09b1438a3d97fc87e407bbfde51`, from the image label) |
| From the base image | `ASPNETCORE_HTTP_PORTS=8080`, `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=true`, `APP_UID=1654` |

## 5. `docker run`

The assessment command is `docker run -p 8080:8080 quotes-api:0.1.0`. I ran it with a name, detached, bound to localhost, and with the configuration this app needs (`evidence/04-docker-run.txt` holds the container ID):

```text
docker run -d --name quotes-api-day5-test -p 127.0.0.1:8080:8080 \
  -e Jwt__SigningKey \
  -e "ConnectionStrings__DefaultConnection=Data Source=/data/quotes.db" \
  --tmpfs /data:rw,uid=1654,gid=1654 quotes-api:0.1.0
43774050bd8ee466fc5c37ee8eed063202ba2c8e855f07c828b1f690d9aa8220
```

- `-e Jwt__SigningKey` takes the value from the calling shell's environment. I generated a random key per run (`openssl rand -base64 48`). It is not in the image, the command line, the repository or the evidence.
- The bare assessment command is **not enough** for this app, and I checked both reasons:
  - Without a signing key the process exits at startup: `Jwt:SigningKey is missing` (`evidence/13-run-without-configuration.txt`; the output shows the unhandled `OptionsValidationException`, no exit code was recorded).
  - With a key but the default database path `Data Source=quotes.db`, it exits with `SQLite Error 14: 'unable to open database file'`, because the non-root user cannot write to `/app` (`evidence/14-run-with-default-db-path.txt`).
- The database lives on a `tmpfs` mount, so it is isolated and disappears with the container. No host directory is mounted.

## 6. `docker ps`

`evidence/05-docker-ps.txt`:

```text
CONTAINER ID   IMAGE              COMMAND                  STATUS         PORTS                      NAMES
43774050bd8e   quotes-api:0.1.0   "dotnet /app/QuotesA…"   Up 5 seconds   127.0.0.1:8080->8080/tcp   quotes-api-day5-test
```

Startup logs (`evidence/06-startup-logs.txt`) show the 7 EF Core migrations applied, `Now listening on: http://[::]:8080` and `Hosting environment: Production`.

## 7. Health endpoint

The application had **no health endpoint**. Before any change, `curl -i http://localhost:8080/health` against the container returned `404 Not Found` (`evidence/07a-health-before-endpoint-added-404.txt`).

I added a minimal liveness endpoint (`AddHealthChecks()` and `MapHealthChecks("/health")` in `Program.cs`, built into ASP.NET Core, no new package). It has no registered checks, so it does not touch the database. It is explicitly anonymous (`AllowAnonymous()`), and limited to `GET` and `HEAD`; other methods return `405` (`evidence/25-final-health-post-405.txt`). This is a deliberate production change, small, with six integration test cases (`HealthEndpointTests`: GET 200, no database command, HEAD 200, and POST/PUT/DELETE 405).

**Log noise.** Each probe writes one Serilog request-log line (visible in the logs). I did not filter them: the logging setup is shared with every endpoint and no orchestrator probes this container yet. If probes run every few seconds, lower the level for `/health` in `UseSerilogRequestLogging` at that point.

`curl -i http://localhost:8080/health` (`evidence/07-health.txt`, first build; the final image gives the same response in `21-final-health.txt`):

```text
HTTP/1.1 200 OK
Content-Type: text/plain
Cache-Control: no-store, no-cache
Server: Kestrel
...
Healthy
```

## 8. Quotes API in the container

All requests used `http://localhost:8080` (files `09` to `11`):

| Request | Result | Shows |
|---|---|---|
| `GET /api/quotes` | `200`, body `[]` | The real quotes endpoint, on an empty isolated database. |
| `POST /api/quotes` with no token | `401`, `WWW-Authenticate: Bearer` | The real JWT pipeline is active. |
| `GET /api/quotes?size=0` | `400`, `Invalid page or size. Size must be between 1 and 100.` | The app's own validation message. |

**These responses came from the container.**

- Port 8080 was free before the run (`netstat` check). No other QuotesApi process was running.
- The container's own log (`evidence/06-startup-logs.txt`) holds one `HTTP GET /health responded 200`, `GET /api/quotes 200`, `POST /api/quotes 401` and `GET /api/quotes 400` entry. These are the same four requests. For the 400 response the `traceId` in the body (`1476b625…`) equals the `TraceId` in the container log line.

I did not insert quotes. The Production environment has no seeded user and creating a quote needs a token, so the data check is an empty list.

### Final image run on port 8080 (evidence `29` to `37`)

After the review changes I removed the first test container and started the final image `quotes-api:0.1.0` (`sha256:353b455f…`) as container `quotes-api-day5-test` on `127.0.0.1:8080`, using the PowerShell steps in section 14 (run in Windows PowerShell 5.1). `29` shows the running container's image ID equals the final image ID and the user is `1654`.

| Request | Result | File |
|---|---|---|
| `GET /health` | `200`, `Healthy` | `31` |
| `GET /api/quotes` | `200`, `[]` | `32` |
| `POST /health` | `405` | `33` |
| `POST /api/quotes` without a token | `401` | `34` |
| `GET /api/quotes?size=0` | `400` | `35` |

`30` is `docker ps`, `36` is `id` inside the container (`uid=1654(app)`), `37` is the container log. An earlier verification run of the same image on port 8081 is kept in `20` to `28` (`28` is the full `docker image inspect`).

### Screenshots

Taken by Kavin from his own PowerShell terminal against the **final implementation**: image `quotes-api:0.1.0` (ID `353b455f8c4c`), container `quotes-api-day5-test` (`3ce135b7da77`) on `127.0.0.1:8080`. They replace an earlier set taken on the first build.

| File | Shows |
|---|---|
| [01-docker-image-and-health.png](evidence/01-docker-image-and-health.png) | `docker ps` with `quotes-api-day5-test` (`quotes-api:0.1.0`, `127.0.0.1:8080->8080/tcp`) and the unrelated Jaeger container. `docker images quotes-api` (ID `353b455f8c4c`, 267 MB disk usage). `curl.exe -i http://localhost:8080/health` returning `200 OK` and `Healthy`. |
| [02-quotes-api-response.png](evidence/02-quotes-api-response.png) | `curl.exe -i http://localhost:8080/api/quotes` returning `200 OK`, JSON content type and `[]`. |
| [03-container-logs.png](evidence/03-container-logs.png) | `docker logs --tail 40 quotes-api-day5-test`: migrations applied, `Now listening on: http://[::]:8080`, `Production`, and the request log lines (`/health` 200, `/api/quotes` 200, `POST /health` 405, `POST /api/quotes` 401, `?size=0` 400). The last two lines are the screenshot requests. |

## Runtime warnings in the container log

Three warnings appear in the startup log, plus one deployment note. None stops the application, and I left all of them alone.

| Warning | Meaning | Decision |
|---|---|---|
| `NonTransactionalMigrationOperationWarning` (`PRAGMA foreign_keys = 0` in migration `SecureCollectionOwner`) | A SQLite migration step cannot run inside a transaction. | Existing migration from an earlier piece. Not changed here. |
| `UsingEphemeralFileSystemLocationInContainer` | ASP.NET Data Protection keys are stored in `/home/app/.aspnet/DataProtection-Keys` and lost with the container. | The API uses JWT and no cookies or antiforgery, so nothing depends on these keys. |
| `NoXMLEncryptorConfiguredKeyMayBePersistedToStorageInUnencryptedForm` | Those keys are not encrypted at rest. | Same reason. If cookies, antiforgery or `IDataProtector` are added later, configure persisted, protected keys first. |
| (Not a log line) `ASPNETCORE_URLS` / HTTPS | The container serves plain HTTP on 8080 and the app has no HTTPS redirect. | TLS is expected at a proxy or ingress. Not configured here. |

## 9. Build and tests (local, Release)

- Build: `evidence/08-build-release.txt`, **0 warnings, 0 errors**.
- Tests: `evidence/12-test-results.txt`, **684 passed, 0 failed, 0 skipped** (680 before the review, plus 4 new health tests).

| Project | Passed |
|---|---|
| Tests.Domain | 29 |
| Quotes.Tests.Unit | 226 |
| Quotes.Tests.Integration | 410 (400 + 4 Day 5 Piece 1 + 6 health) |
| Quotes.Tests.SqlServer | 19 (Docker/Testcontainers) |

- The Day 5 Piece 1 regression tests (`QuoteListQueryCountTests`) are included and pass.
- GitHub CI has not run on this branch.

## 10. Why no Dockerfile

`Microsoft.NET.Sdk.Web` already knows the app's runtime, entry point, port and assets. The SDK builds the image layers directly from `dotnet publish`, using the base image and tag in the `.csproj`. There is no second file that can drift from the project, no `COPY`/`RUN` steps and no Docker build context. It needs the SDK and a Docker daemon (to load the image locally). A Dockerfile is still the right tool when the image needs OS packages, extra files or multi-stage steps.

## 11. Alpine compatibility

| Concern | Finding |
|---|---|
| **SQLite native library** | The real problem. `--os linux --arch x64` publishes `linux-x64`, which ships the **glibc** `libe_sqlite3.so`. On Alpine (musl) the container crashed at startup: `Error relocating /app/libe_sqlite3.so: fcntl64: symbol not found` (`evidence/05a-baseline-crash-glibc-sqlite.txt`). The `.csproj` override above publishes `linux-musl-x64` for an Alpine base image, and the container then ran. It applies only to container publishing (section 2), so ordinary builds, tests and a plain `dotnet publish -r linux-x64` are unchanged. |
| **Globalization** | The base image sets `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=true` (no ICU). I did not audit the code for culture-specific formatting or sorting. The container ran correctly for the requests above, and non-English cultures were not tested. |
| **Non-root** | The image runs as UID 1654. `/app` is not writable, which is why the database path must be configured (section 5). |
| **Database path** | The default `quotes.db` is relative to `/app`. Set `ConnectionStrings__DefaultConnection` to a writable path. A `tmpfs` or a volume owned by UID 1654 works. |
| **SQL Server provider** | `Microsoft.Data.SqlClient` is in the image but was not exercised. The container ran against SQLite only. |
| **Data Protection keys** | A warning says keys are stored in `/home/app/.aspnet/DataProtection-Keys` and lost with the container. The API uses JWT and no cookies or antiforgery, so I did not change it. |
| **Telemetry** | OTLP export (set only in `appsettings.Development.json`) and the Azure Monitor export (`ApplicationInsights:Enabled=false`) are off by configuration in Production. I did not capture network traffic to prove there were no outbound calls. |

## 12. What I learned

- The SDK's container publishing replaces a Dockerfile for a simple web app, but it does not choose a musl runtime for an Alpine base image. A glibc native library fails at startup and only a real container run shows it.
- The test that matters here is to run the image. The build succeeded in both the broken and the fixed state.
- Obsolete property warnings are worth fixing at once: `ContainerImageName` became `ContainerRepository`.
- A non-root container cannot write to `/app`. A relative database path is a hidden dependency on the working directory.
- A shell can rewrite arguments (`/t:` in Git Bash). When a command "does not exist", check what the shell sent.

## 13. What would break this

- A different base image family (Debian) would make the musl override wrong. The condition looks for `alpine` in `ContainerBaseImage`.
- A new native dependency without a musl build would fail only at runtime in the container.
- A missing `Jwt__SigningKey`, or a database path the non-root user cannot write, stops the app at startup.
- Without Docker running, the publish fails when it loads the image into the local daemon.
- Changing `ContainerImageTag` without updating the run command runs the old image.
- Port 8080 already in use on the host blocks the `-p` mapping.

## 14. Reproduction

PowerShell (Windows):

```powershell
cd QuotesApi
dotnet publish --os linux --arch x64 /t:PublishContainer
docker image inspect quotes-api:0.1.0

# Random signing key, kept only in this shell's environment (never written to a file).
# Works in Windows PowerShell 5.1 (RandomNumberGenerator.Fill() needs newer .NET).
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try {
    $bytes = New-Object byte[] 48
    $rng.GetBytes($bytes)
    $env:Jwt__SigningKey = [Convert]::ToBase64String($bytes)
}
finally {
    $rng.Dispose()
}

docker run -d --name quotes-api-day5-test -p 127.0.0.1:8080:8080 `
  -e Jwt__SigningKey `
  -e "ConnectionStrings__DefaultConnection=Data Source=/data/quotes.db" `
  --tmpfs /data:rw,uid=1654,gid=1654 quotes-api:0.1.0

curl.exe -i http://localhost:8080/health
curl.exe -i http://localhost:8080/api/quotes
docker logs quotes-api-day5-test

docker stop quotes-api-day5-test
docker rm quotes-api-day5-test
Remove-Item Env:Jwt__SigningKey
```

Git Bash (what I used):

```bash
cd QuotesApi
# Stop MSYS from rewriting /t:PublishContainer
MSYS_NO_PATHCONV=1 dotnet publish --os linux --arch x64 /t:PublishContainer

Jwt__SigningKey=$(openssl rand -base64 48) docker run -d --name quotes-api-day5-test \
  -p 127.0.0.1:8080:8080 -e Jwt__SigningKey \
  -e "ConnectionStrings__DefaultConnection=Data Source=/data/quotes.db" \
  --tmpfs /data:rw,uid=1654,gid=1654 quotes-api:0.1.0
```

## Commands used for the review evidence files

Only commands I actually ran in this session are listed. Run from `QuotesApi/` in Git Bash. `<scratch>` is a temporary output folder outside the repository.

| File | Command |
|---|---|
| `15a` | `dotnet publish -c Release -r linux-x64 --self-contained false -o <scratch>` with the first, broader override (no `PublishContainer` condition). Output showed `linux-musl-x64`. |
| `15b` | The same command after the `PublishContainer` condition was added. Output shows `linux-x64`. |
| `15c` | `MSYS_NO_PATHCONV=1 dotnet publish --os linux --arch x64 /t:PublishContainer -p:ContainerImageTag=0.1.0-verify` (temporary tag, removed afterwards). |
| `17a` | `dotnet publish -c Release -r linux-x64 --self-contained false -o <scratch>` (final project file). |
| `17b` | `MSYS_NO_PATHCONV=1 dotnet publish --os linux --arch x64 /t:PublishContainer` (final project file). |
| `17c` | `dotnet publish -r linux-x64 --self-contained false -c Release @guard.rsp`; `guard.rsp` is saved as `17d`. |

## Known limitations

- Tested on one Windows machine with Docker Desktop. `linux/amd64` only; arm64 was not built.
- The final run used an empty database, so I did not read real quotes through the container.
- Sensitive-data check: I read all three screenshots and scanned every text file. No tokens, signing keys, passwords or connection secrets appear. The screenshots do show the local Windows user folder (`C:\Users\Kavin`), a terminal tab title and a Data Protection key ID (an identifier, not key material). The signing key was never written anywhere.
- The image is 267 MB. I did not try trimming or ReadyToRun.
- Evidence `01a` to `14` (text files) come from the first build (ID `2b150f2a…`), before the review changes; the three screenshots and evidence `17` to `37` come from the final image (`353b455f…`), including the port 8080 run (`29` to `37`).
- The build output (`08`) and test results (`12`) were rerun on the final code: 0 warnings, 0 errors, 684 tests passed.
- The tag `quotes-api:0.1.0` moved to the final image when I rebuilt it. I did not delete any image by command, and the first-build image `2b150f2a…` no longer appears in `docker images`.
- The musl override reads the process command line. The guard turns a missed override into a build error, but I could only trigger that path with a response file; other invocation styles were not exhaustively tried.
- Health probes add one request-log line each (not filtered).
