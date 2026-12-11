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
    <ContainerBaseImage>mcr.microsoft.com/dotnet/aspnet:10.0-alpine</ContainerBaseImage>
  </PropertyGroup>

  <PropertyGroup Condition="'$(RuntimeIdentifier)' == 'linux-x64' and $(ContainerBaseImage.Contains('alpine')) and $([System.Environment]::CommandLine.Contains('PublishContainer'))">
    <RuntimeIdentifier>linux-musl-x64</RuntimeIdentifier>
  </PropertyGroup>
```

Three differences from the assessment text, each with evidence:

1. **`ContainerRepository` instead of `ContainerImageName`.** SDK 10.0.404 reports `warning CONTAINER003: The property 'ContainerImageName' was set but is obsolete - please use 'ContainerRepository' instead` (`evidence/01a-publish-with-ContainerImageName-warning.txt`). The image name is still exactly `quotes-api`.
2. **The musl runtime identifier.** This is the only change that affects how the app works. See section 11.
3. **A `/health` endpoint was added.** See section 7.

**The musl override applies only to container publishing.** My first version of the override also switched an ordinary `dotnet publish -r linux-x64` to `linux-musl-x64`, because `ContainerBaseImage` is always set. I found this by testing it (`evidence/15a-…`) and added a third condition: the process command line must contain `PublishContainer`. After the change:

- `dotnet publish -c Release -r linux-x64 --self-contained false` stays `linux-x64` (`evidence/15b-…`).
- The assessment command still publishes `linux-musl-x64` and the resulting container serves `/health` with 200 (`evidence/15c-…`, run on a temporary tag that I removed afterwards).
- Plain `dotnet build` and the tests set no runtime identifier, so they never matched the condition.

Limits of this approach: it reads the command line, which is a convenience, not a contract. A different way of invoking the container target, for example `dotnet publish -p:PublishContainer=true` without the target name, would not match and would publish glibc. In that case pass `-r linux-musl-x64` explicitly.

## 3. Publish command and output

Run from `QuotesApi/` (`evidence/01-dotnet-publish.txt`, exit code 0):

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

From `evidence/02-image-inspect-full.json` and `evidence/03-image-config.json`. The numbers are from the final image.

| Property | Value |
|---|---|
| Name and tag | `quotes-api:0.1.0` |
| Image ID | `sha256:2b150f2a1fb281c3970f7d017828f2d198a15321eb52ff77088249ef4bc1569e` |
| Size | 266,527,343 bytes (about 267 MB uncompressed). Docker Desktop's `docker images` shows `DISK USAGE 267MB` and `CONTENT SIZE 78.6MB` (compressed content), see the screenshot. |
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
  - Without a signing key the process exits at startup: `Jwt:SigningKey is missing` (`evidence/13-run-without-configuration.txt`, exit 139).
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

I added a minimal liveness endpoint (`AddHealthChecks()` and `MapHealthChecks("/health")` in `Program.cs`, built into ASP.NET Core, no new package). It has no registered checks, so it does not touch the database. It is anonymous. This is a deliberate production change, small, with two integration tests (`HealthEndpointTests`).

`curl -i http://localhost:8080/health` (`evidence/07-health.txt`):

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

### Screenshots

Taken by Kavin from his own PowerShell terminal. The container ID and the `Up` times differ from the text files because the commands were rerun later.

| File | Shows |
|---|---|
| [01-docker-image-and-health.png](evidence/01-docker-image-and-health.png) | `docker ps` with `quotes-api-day5-test` (`quotes-api:0.1.0`, `127.0.0.1:8080->8080/tcp`) and the unrelated Jaeger container. `docker images quotes-api` (ID `2b150f2a1fb2`, 267 MB disk usage). `curl.exe -i http://localhost:8080/health` returning `200 OK` and `Healthy`. |
| [02-quotes-api-response.png](evidence/02-quotes-api-response.png) | `curl.exe -i http://localhost:8080/api/quotes` returning `200 OK`, JSON content type and `[]`. |
| [03-container-logs.png](evidence/03-container-logs.png) | `docker logs --tail 40 quotes-api-day5-test`: migrations applied, `Now listening on: http://[::]:8080`, `Production`, and the request log lines (`/health` 200, `/api/quotes` 200 / 401 / 400). Two later lines are Kavin's own screenshot requests. |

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
- Tests: `evidence/12-test-results.txt`, **680 passed, 0 failed, 0 skipped**.

| Project | Passed |
|---|---|
| Tests.Domain | 29 |
| Quotes.Tests.Unit | 226 |
| Quotes.Tests.Integration | 406 (400 + 4 Day 5 Piece 1 + 2 new) |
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

```bash
cd QuotesApi
# Git Bash only: stop MSYS from rewriting /t:PublishContainer
MSYS_NO_PATHCONV=1 dotnet publish --os linux --arch x64 /t:PublishContainer
docker image inspect quotes-api:0.1.0

# Run with a random signing key and a throwaway in-memory database directory
Jwt__SigningKey=$(openssl rand -base64 48) docker run -d --name quotes-api-day5-test \
  -p 127.0.0.1:8080:8080 -e Jwt__SigningKey \
  -e "ConnectionStrings__DefaultConnection=Data Source=/data/quotes.db" \
  --tmpfs /data:rw,uid=1654,gid=1654 quotes-api:0.1.0

curl -i http://localhost:8080/health
curl -i http://localhost:8080/api/quotes
docker logs quotes-api-day5-test
docker stop quotes-api-day5-test && docker rm quotes-api-day5-test
```

## Known limitations

- Tested on one Windows machine with Docker Desktop. `linux/amd64` only; arm64 was not built.
- The final run used an empty database, so I did not read real quotes through the container.
- Sensitive-data check: I read all three screenshots and scanned every text file. No tokens, signing keys, passwords or connection secrets appear. The screenshots do show the local Windows user folder (`C:\Users\Kavin`), a terminal tab title and a Data Protection key ID (an identifier, not key material). The signing key was never written anywhere.
- The image is 267 MB. I did not try trimming or ReadyToRun.
- The image shown in the evidence and screenshots (ID `2b150f2a…`) was built before I narrowed the musl condition. I rebuilt on a temporary tag afterwards (`evidence/15c-…`), confirmed it ran, and removed that tag. A rebuild always produces a new image ID, so the ID in this document is the one that was inspected and screenshotted.
- The build output (`08`) and test results (`12`) were rerun on the final `.csproj` and are the latest. The other evidence files come from the earlier run of the same code apart from the narrowed condition.
