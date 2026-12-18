# Day 5 Piece 4: Deploy the Quotes API with the Azure Developer CLI (azd)

> **Status: DEPLOYED.** The Quotes API is live on Azure Container Apps in `thinkschool-rg`, deployed with `azd` (`azd provision`, `azd publish quotes-api`, `azd up`). The HTTPS URL is `https://quotes-api.<APP-DOMAIN>/`; the unique part of the default domain is redacted here (it is in the local `azd` environment as `SERVICE_QUOTES_API_URI`). Results are in sections 6a and 6b. Everything below the results that is labelled planned was the pre-deployment plan.

## 1. Objective

Deploy the Quotes API (image built without a Dockerfile in Piece 2) to the existing Azure Container Apps environment from Piece 3, using `azd`, an `azure.yaml` file and Bicep. Reuse `thinkschool-rg` and `thinkschool-env`; create nothing else beyond what the app needs.

### Assessment requirements

| Requirement | Result | Evidence |
|---|---|---|
| `azd init` | `azd init --minimal -e quotes-api-day5` succeeded; `--from-code` needs an interactive menu and failed non-interactively | `02`, `03` |
| `azure.yaml` | one `containerapp` service for `./QuotesApi` | section 4 |
| Bicep | `infra/main.bicep`, build and lint clean, preview and what-if checked | `05`, `10`, `11`, `16`, `23` |
| `azd up` to `thinkschool-rg` / `thinkschool-env` (Central India) | exit 0, only the registry, identity, role assignment and container app were added | `20`, `21`, `24`, `25` |
| Live HTTPS URL | `https://quotes-api.<APP-DOMAIN>/` (default domain redacted) | `24`, `25` |
| `curl` `/health` returns 200 | `HTTP/1.1 200 OK`, body `Healthy` | `25` |

## 2. How to read the claims

| Label | Meaning |
|---|---|
| **VERIFIED** | I ran it or read it myself in this session; the output is in `evidence/`. |
| **INFERRED** | Concluded from evidence, not observed directly. |
| **UNVERIFIED** | Not tested. Stated as an assumption or a risk. |
| **USER-PROVIDED** | Came from Kavin, not captured by me. |

## 3. Azure Developer CLI versus Azure CLI

| | `az` (Azure CLI) | `azd` (Azure Developer CLI) |
|---|---|---|
| Works at the level of | Individual resources and commands | A whole application: infrastructure plus code |
| Typical command | `az containerapp create ...` | `azd up` = provision infrastructure, then package, publish and deploy the code |
| Configuration | Flags | `azure.yaml` (what the app is) and Bicep under `infra/` (what Azure resources it needs) |
| State | None locally | A named environment under `.azure/` holding the subscription, region and values |

I use `az` in this piece for read-only checks (and `az acr login` only if the manual fallback in section 6 is needed). Publishing is done with `azd publish`.

## 4. `azure.yaml`

[`azure.yaml`](../../azure.yaml) at the repository root. One service, `quotes-api`: project `./QuotesApi`, language `dotnet`, host `containerapp`. There is no Dockerfile; `azd` builds the image with the .NET SDK container support. The base image comes from `QuotesApi.csproj`. The csproj also sets `ContainerRepository=quotes-api` and `ContainerImageTag=0.1.0`, but the installed `azd` binary contains `-p:ContainerRepository=`, `-p:ContainerImageTag=` and `-p:ContainerRegistry=` options (**INFERRED** from its strings), so it can override them. The deployed image is therefore **not assumed** to be `quotes-api:0.1.0`; the real reference will be read from `SERVICE_QUOTES_API_IMAGE_NAME` after publishing and recorded here (see section 6, step 5). No naming overrides were added. **VERIFIED:** `azd` 1.40.2 loads this file (`azd package` and `azd provision --preview` both read it).

## 5. Infrastructure as code

[`infra/main.bicep`](../../infra/main.bicep) and [`infra/main.parameters.json`](../../infra/main.parameters.json). Scope: the existing resource group `thinkschool-rg`.

| Resource | Action | Notes |
|---|---|---|
| Resource group `thinkschool-rg` | Existing, not touched | Template is deployed *into* it |
| Container Apps environment `thinkschool-env` | Existing, referenced with `existing` | ARM what-if reports `Ignore` |
| Container Registry `thinkschoolkavinacr` | **Create** | Basic, admin user off, registry permission mode pinned to `LegacyRegistryPermissions` |
| Managed identity `id-quotes-api` | **Create** | User-assigned, so the pull permission exists before the app does |
| Role assignment AcrPull on the registry | **Create** | Pull-only. Honored in the legacy permissions mode that is pinned |
| Container App `quotes-api` | **Create** | Consumption profile, external HTTPS ingress, target port 8080, 0.25 vCPU / 0.5 GiB, min replicas 0, max replicas 1, HTTP concurrency scale rule, startup/liveness/readiness probes on `/health` |

Not created: Log Analytics, Application Insights, Key Vault, a second resource group or environment.

Guards in the template (**VERIFIED**, `evidence/12`):
- `resourceGroupName` is `@allowed(['thinkschool-rg'])` and `location` is `@allowed(['centralindia'])`. A wrong value is rejected before anything is created.
- `jwtSigningKey` is `@secure()` with `@minLength(44)`. A real deployment validation rejects a 5-character key. `what-if` does **not** enforce this, so use `az deployment group validate` for that check.
- New resources carry non-sensitive tags: `azd-env-name`, `project=thinkschool`, `assessment=day5-piece4`, `managed-by=azd`. The existing group and environment are not modified.

### Why there is no placeholder image

A container app needs an image when it is created, and the new registry starts empty. The usual `azd` pattern creates the app with a public placeholder image first and swaps the real image in at deploy time. That does not work here:

- The app needs `Jwt__SigningKey` to start. `azd deploy` replaces only the image, so the real revision would not have the key unless the placeholder also received it. The requirement is that a placeholder never receives the secret.
- The only placeholder with the right port (Microsoft's ASP.NET sample) returns 404 on `/health`, so the HTTP probes would have to be left out and added later by a second provision.

So the template has **two stages** controlled by one parameter, `quotesApiImageName`:

1. **Image empty** → registry, identity and role assignment only. No app.
2. **Image set** → the app is created with that real image, the secret reference and the `/health` probes already in its first revision.

## 6. Deployment procedure (followed; results in 6a and 6b)

Run from the repository root. `azd` is at `C:\Users\Kavin\AppData\Local\Programs\Azure Dev CLI\azd.exe` (not on `PATH` in the session I used). Each step marked **[APPROVAL]** needs its own explicit approval.

### Preferred: azd-native publishing

| # | Step | Command |
|---|---|---|
| 1 | Verify the environment and target | `azd env list` (default must be `quotes-api-day5`); `azd env get-value AZURE_RESOURCE_GROUP` = `thinkschool-rg`; `azd env get-value AZURE_LOCATION` = `centralindia`; run the scope check below |
| 2 | Preview stage 1 | `azd provision --preview` (expect the environment skipped; ARM what-if: 3 creates) |
| 3 | **[APPROVAL 1]** Provision stage 1 | `azd provision` creates the registry, identity and AcrPull assignment. Its outputs, including `AZURE_CONTAINER_REGISTRY_ENDPOINT`, are stored in the `azd` environment |
| 4 | Build and push the image | `azd publish quotes-api` |
| 5 | Verify the image reference | `azd env get-value SERVICE_QUOTES_API_IMAGE_NAME` must be a `thinkschoolkavinacr.azurecr.io/...` reference. Record the real repository and tag in this README. If it is empty, stop and diagnose; do not guess a value |
| 6 | Preview stage 2 | `azd provision --preview` (expect 4 creates in ARM what-if, the container app being the 4th) |
| 7 | **[APPROVAL 2]** Create the app | `azd up` (provision creates the app from the published image; `azd` then builds and deploys the current code) |
| 8 | Verify live | `curl -i https://<app domain>/health` returns 200 `Healthy`; `POST /api/quotes` without a token returns 401; list environment variable **names** only (never values) with `az containerapp show -n quotes-api -g thinkschool-rg --query "properties.template.containers[0].env[].name" -o tsv`; capture logs (section 11) |

**Pre-deployment scope check (N4).** Before steps 3 and 7, confirm the target is the real group and not just a parameter that says so:

```text
az group show -n thinkschool-rg --query "{name:name,location:location,state:properties.provisioningState}" -o tsv
azd env get-value AZURE_RESOURCE_GROUP
az deployment group what-if -g thinkschool-rg --template-file infra/main.bicep --parameters environmentName=quotes-api-day5 resourceGroupName=thinkschool-rg location=centralindia jwtSigningKey=<dummy 44+ characters> --no-pretty-print -o json
```

Every `resourceId` in the what-if result must contain `/resourceGroups/thinkschool-rg/`. **VERIFIED** for both stages (`evidence/19`): all changes are in `thinkschool-rg`. The `azd` provision scope is its `AZURE_RESOURCE_GROUP` value, the same variable that fills the `resourceGroupName` guard (**INFERRED**: `azd` reported "0 resource groups" for the environment before that variable was set, `evidence/07`). A Bicep scope assertion was evaluated and **not used**: the `assert` statement is, as far as I know, still an experimental Bicep feature, I did not verify it in the installed version, and an unsupported feature in the template would be worse than an explicit pre-check. The Central India guard is unchanged.

**Compatibility of `azd publish` with the installed 1.40.2 (N1).**
- Copilot found that `azd publish` can resolve a partial target before the container app exists, but it reviewed `azd`'s main branch, not 1.40.2. I could not read 1.40.2's source.
- **VERIFIED in 1.40.2, no resources created:** with `AZURE_RESOURCE_GROUP` set, `azd publish` got as far as "Logging into registry" and failed there for a missing `AZURE_CONTAINER_REGISTRY_ENDPOINT` (`evidence/07`, attempt 2). It did not report a missing container app. That endpoint is an output of the stage 1 template, so it will exist after step 3.
- **UNVERIFIED:** `azd`'s build, the push, the target resolution after login, and that `azd publish` writes `SERVICE_QUOTES_API_IMAGE_NAME`. Step 5 checks the last one, and this is why step 6 reads the value instead of assuming it.

### Fallback only: manual SDK publishing

Use this only if `azd publish` fails for a reason that cannot be fixed. It explicitly uses `-r linux-x64`, so the existing musl override and the `QUOTES001` guard in `QuotesApi.csproj` apply:

```text
az acr login --name thinkschoolkavinacr
dotnet publish QuotesApi/QuotesApi.csproj -c Release -r linux-x64 -p:PublishProfile=DefaultContainer /t:PublishContainer -p:ContainerRegistry=thinkschoolkavinacr.azurecr.io -p:ContainerRepository=quotes-api -p:ContainerImageTag=bootstrap
azd env set SERVICE_QUOTES_API_IMAGE_NAME thinkschoolkavinacr.azurecr.io/quotes-api:bootstrap
```

In Git Bash prefix the `dotnet` line with `MSYS_NO_PATHCONV=1`. The same `-r linux-x64` build was run locally and succeeded (`evidence/08`, variant B).

**Bounded retry for role propagation (L11).** The AcrPull assignment is created in step 3, well before the app pulls in step 7, so propagation should be complete. If the first revision still fails with an authorization error pulling the image: wait 60 seconds, retry once, at most 5 attempts in total, then stop and diagnose. Never enable the registry admin user as a workaround.

## 6a. Stage 1 results (ACTUAL, executed once)

| Item | Result | Evidence |
|---|---|---|
| Command | `azd provision -e quotes-api-day5 --no-prompt` | `20` |
| Exit status, duration | 0; 43 s measured by the shell (azd reported 41 s) | `20` |
| Pre-run preview | exit 0; environment skipped, registry create, no modify or delete | `20` |
| Resources created | Registry `thinkschoolkavinacr`, identity `id-quotes-api`, one AcrPull role assignment (3). The deployment's operation list shows only creates and reads of these | `21` |
| Registry | Basic, Central India, `adminUserEnabled: false`, anonymous pull off, `roleAssignmentMode: LegacyRegistryPermissions`, state `Succeeded`, login server `thinkschoolkavinacr.azurecr.io`; anonymous `GET /v2/` returns 401 (endpoint reachable, auth required) | `21` |
| Identity | `id-quotes-api` exists in Central India | `21` |
| AcrPull | Role AcrPull, principal type ServicePrincipal, equal to the `id-quotes-api` principal (compared in the shell, ids not printed), scope equals the registry resource ID (case-insensitive compare) | `21` |
| Tags | Registry and identity carry `assessment=day5-piece4`; the role assignment cannot be tagged, as documented in section 13 | `21` |
| Existing environment | `thinkschool-env`: Central India, `Succeeded`, `WorkloadProfiles`, untouched | `21` |
| Container Apps in the group | 0 | `21` |
| Resources in `thinkschool-rg` | `thinkschool-env`, registry, identity (role assignments are not listed by `az resource list`) | `21` |
| Deletions or replacements | none in the deployment operations | `21` |
| azd environment | outputs recorded: registry endpoint and name, environment name, service name, resource group. `SERVICE_QUOTES_API_IMAGE_NAME` still empty | `21` |
| Permission of the deploying identity | the signed-in user's object id is one of the Owner assignees at the group scope (checked in the shell, ids not printed) | this session |

**Verified:** everything in the table. **Not verified:** the registry push permission (no image pushed), AcrPull working at pull time, and anything about the container app. **Cost:** the Basic registry accrues about 0.1666 USD per day at list price from creation (approved); the identity and role assignment are free.

## 6b. Stage 2 results: publish, preview, `azd up` and live verification (ACTUAL)

| Step | Command | Result | Evidence |
|---|---|---|---|
| Publish | `azd publish quotes-api -e quotes-api-day5` | exit 0, 28 s. First real `azd` build and push. Registry login, build and push all worked, which also shows the Owner can push | `22` |
| Image reference | `azd env get-value SERVICE_QUOTES_API_IMAGE_NAME` | populated by `azd publish`: `thinkschoolkavinacr.azurecr.io/thinkschool-quotes-api/quotes-api-quotes-api-day5:azd-deploy-<timestamp>`. **Not** `quotes-api:0.1.0`: `azd` overrode repository and tag (N2) | `22` |
| Preview | `azd provision --preview`, ARM what-if | Container App Create, `thinkschool-env` ignored, identity no change. Two Modify entries inspected before deploying (below). No replace, no delete | `23` |
| Deploy | `azd up -e quotes-api-day5 --no-prompt` | exit 0, 76 s (`azd`: provisioning 39 s, deploying 30 s) | `24` |
| Live | `curl` on the HTTPS URL | `/health` **200** `Healthy`; `GET /api/quotes` **200** `[]`; `POST /api/quotes` without a token **401** with `www-authenticate: Bearer`; plain HTTP returns **301** to HTTPS | `25` |
| Revision | `az containerapp revision list` | one active revision, 100% traffic, `Healthy`, `RunningAtMaxScale`, 1 replica, running the image published by `azd up`'s own publish step | `25` |
| Config | `az containerapp show` | min 0 / max 1, 0.25 vCPU, 0.5Gi, single-revision mode, port 8080, `allowInsecure: false`, tags present | `25` |
| Probes | same | Startup `/health` 5 s x 10, Liveness 30 s x 3, Readiness 10 s x 3, timeout 3 s: all present in the deployed revision | `25` |
| Secret | same | env names `ASPNETCORE_ENVIRONMENT`, `Jwt__SigningKey` (as `secretRef: jwt-signing-key`), `ConnectionStrings__DefaultConnection`; one secret name `jwt-signing-key`; registry pulled by user-assigned identity, no password secret. No value printed | `25` |
| Logs | `az containerapp logs show --type console` and `--type system` | migrations applied, `Hosting environment: Production`, listening on 8080, readiness probe `/health` 200 every 10 s. System log: one StartUp probe failure at container start (about 2 s before the app was listening, within the 10-failure allowance), then the first revision deactivated and the `azd deploy` revision took 100% | `26` |
| Preserved | registry, role assignment, environment | registry still Basic, admin off, anonymous pull off, legacy permission mode; one AcrPull assignment for `id-quotes-api`; `thinkschool-env` Central India, `Succeeded`. Resources in the group: environment, registry, identity, container app | `25` |

**The two Modify entries in the preview (stopped and inspected before deploying).** Registry: three properties listed as deleted are server defaults the template does not set; their current values are the defaults, so no effective change. Role assignment: the before-value is the identity's real principal and the after-value is an expression the what-if cannot resolve (`principalType` flagged `NoEffect`). Both were **INFERRED** benign before `azd up` and **confirmed** by evidence 25 afterwards (settings and assignment unchanged).

**What `azd up` did.** Because `SERVICE_QUOTES_API_IMAGE_NAME` was set, provisioning created the app from the already published image with the secret and probes in its first revision. `azd` then built and pushed a second image (a new `azd-deploy-` tag) and `azd deploy` replaced the image: it kept the template's environment variables, secret reference and probes (**VERIFIED**, answering the earlier inference). The registry now holds two tags of the repository.

**Verified now (were unverified before):** `azd` build and push; owner push permission; AcrPull working at pull time (the app pulled from the registry with no admin credentials and no retries needed); `azd publish` writes `SERVICE_QUOTES_API_IMAGE_NAME`; probes on Container Apps; secret reference preserved by `azd deploy`; `azd` provisions into the `AZURE_RESOURCE_GROUP` group.

**Still unverified:** scale-to-zero and cold-start behavior (3 minutes after the last request the app still had 1 replica; the default cool-down is longer, not observed to completion); whether `azd` passes a runtime identifier when building (the image ran correctly, so SQLite loads); `X-Forwarded-For` handling; remaining free-trial credit. Authorized endpoints were not exercised (no user exists, as documented in section 8).

**Limitations of the running system.** SQLite is in `/tmp` and is lost on restart, redeploy and scale-to-zero. No rate limit on login (M3 accepted). The signing key is a plain Container Apps secret (L3 accepted). There is no CORS, security-header or HSTS handling (L9). Container Apps logs are not retained (no workspace), so log capture is live-tail only. The public URL receives unsolicited requests (one `GET /` 404 of unknown origin appears in the log).

**Cost now running.** Registry Basic about 0.1666 USD per day. The container app is on the Consumption profile with 0.25 vCPU / 0.5 GiB: idle time bills only the small idle rate while a replica is up and nothing once scaled to zero; requests are 0.40 USD per million. Usage so far is a few minutes of one replica and a handful of requests, far inside the monthly free grants. I have not measured an actual bill.

## 7. Compatibility with the installed azd (1.40.2)

| Item | Status |
|---|---|
| `azd init --from-code` | **VERIFIED limitation:** detects the .NET service, then needs an interactive menu (`evidence/02`). |
| `azd init --minimal` | **VERIFIED:** exit 0, creates `azure.yaml` (`evidence/03`). |
| Resource-group-scoped Bicep with an existing group | **VERIFIED:** `azd provision --preview` accepts it (`evidence/10`, `16`). |
| Empty-image stage and image-set stage through `azd` | **VERIFIED:** preview creates the registry only, then the registry and the app (`evidence/10`, `16`). |
| `azd package` | **VERIFIED:** exit 0 but "No artifacts were found". It does **not** build a container (`evidence/06`). |
| How `azd` builds the image | **INFERRED** from the strings in `azd.exe`: `-p:PublishProfile=DefaultContainer`, `/t:PublishContainer`, `-p:ContainerRepository=`, `-p:ContainerImageTag=`, `-p:ContainerRegistry=`, `-p:ContainerEngine=`. No `-p:RuntimeIdentifier` string was found, so whether `azd` passes a runtime identifier is **UNVERIFIED**. |
| Local equivalent of that build | **VERIFIED:** both variants (with and without `-r linux-x64`) build on the Alpine base and the no-`-r` image ran as uid 1654 with `/tmp/quotes.db` writable (`evidence/08`, `09`). **This is a local equivalent, not an `azd` build.** |
| `azd`'s own build | **UNVERIFIED.** Three local `azd publish` attempts all failed at the registry login, before any build (`evidence/07`). It can only be observed once the registry exists. |
| Musl compatibility under `azd` | **INFERRED**: with `-r linux-x64` the existing override applies; without `-r` the image ships all native libraries and SQLite loaded. The `QUOTES001` guard is unchanged and would fail the build rather than ship an incompatible image. |
| Owner can push to the new registry | **UNVERIFIED** (the registry does not exist). Microsoft documents that in the legacy mode Owner and Contributor keep push permission; the template pins that mode. |

### 7.1 What each build-related file proves (N3)

| Evidence | What it is | What it proves | What it does not prove |
|---|---|---|---|
| `06` | Actual `azd package` output | `azd` reads `azure.yaml`; exit 0 | It built no container ("No artifacts were found") |
| `07` | Three actual `azd publish` attempts | `azd` reaches the registry-login step once `AZURE_RESOURCE_GROUP` is set | All three failed before any build; nothing was built or pushed |
| `08` | Local equivalent builds with the SDK (variant A without `-r`, variant B with `-r linux-x64`), against the local Docker daemon | The project builds on the Alpine base both ways | It is **not** an `azd` build and not a registry push |
| `09` | Local run of variant A | The image runs as non-root, `/tmp/quotes.db` is writable, `/health` is `Healthy` | Behavior on Azure |
| not available | Actual publishing to a registry | | **Unverified**: no registry exists yet |

Variant B (with `-r linux-x64`) exercises the project's musl override and `QUOTES001` guard, and it is the form the fallback uses. It is the closer equivalent to a registry publish only if `azd` passes a runtime identifier, which I could not confirm in 1.40.2. Both variants succeed locally, so the outcome does not depend on the answer. The original command output files were not altered.

## 8. Security

**Authentication.** The application's internal JWT and Microsoft Entra ID implementation is unchanged. Entra is disabled by default (`EntraId:Enabled=false`) and no Entra setting is deployed. `ASPNETCORE_ENVIRONMENT=Production`.

**JWT signing key.**
- Generated locally with `openssl rand -base64 48` and stored only in the git-ignored `azd` environment. It is passed to Bicep as a secure parameter, stored as a Container Apps secret and referenced with `secretRef`. **VERIFIED:** it decodes to 48 bytes, above the application's 32-byte minimum (checked without printing it), and no secret-shaped content was found in any new or changed file (`evidence/18`; the exact value could not be searched for, see there).
- Bicep cannot decode Base64, so the template enforces only the 44-character floor. The decoded length is checked before deployment and the application validates the key again at startup and refuses to start on a bad key. To re-check: `grep '^JWT_SIGNING_KEY=' <env file> | cut -d= -f2- | tr -d '"' | base64 -d | wc -c` should print at least 32 (do not print the value).
- `azd env get-values` is never run. The environment's `.env` file is also unreadable to this session's permission rules, which I respected.
- The placeholder problem is gone: there is no placeholder image, so no non-API container ever receives the key. **UNVERIFIED until deployment:** that the first real revision has the secret reference (to check by listing the env var *names* only).

**Controls the application does not have.** There is no CORS, rate limiting, security-header, HSTS or forwarded-headers handling. The documentation does not claim any. Container Apps ingress redirects HTTP to HTTPS (`allowInsecure: false`). I made no unrelated middleware changes (L9, deferred).

**Verified:** `/health` returns only `Healthy`; protected endpoints return 401 without a token (`evidence/09`); no OpenAPI endpoint; errors are generic in Production.

**Authorized-request verification is not possible** with the existing design. There is no register endpoint and the only seeded user is Development-only. I will not mint a token, switch the environment to Development or add users without approval. Phase 4 would verify the 401 path only; the existing integration tests cover the real login flow.

### Login endpoint: CPU exhaustion (M3). Accepted limitation for this temporary deployment; no source changed

**Decision.** Application source changes are deferred. This deployment is a temporary assessment deployment with no users, and the limitation below is accepted and documented, not fixed.

**Accepted limitation (VERIFIED in code).**
- `POST /api/auth/login` is anonymous and every attempt runs an expensive BCrypt verification (work factor 12), including unknown emails (a dummy hash is verified on purpose so timing does not reveal which emails exist).
- A request flood can therefore exhaust the 0.25 vCPU of the single replica **even when the database contains no users**.
- Max replicas 1 caps cost, not availability.
- **Production deployment requires further abuse protection** (rate limiting at the application and/or an edge layer).

**Future improvement (not implemented in this piece).** A global concurrency limiter, using ASP.NET Core's built-in rate limiter (no new package):
- `AddRateLimiter` with a concurrency policy `login`: **one permit, zero queue**, applied with `.RequireRateLimiting("login")` to `/api/auth/login` only. `/health` and other endpoints are untouched.
- It limits simultaneous BCrypt work but **does not guarantee availability**: legitimate users can also be rejected while an attacker holds the permit.
- A concurrency limiter **does not add `Retry-After` metadata by itself**. A fixed `Retry-After` header would need explicit rejection handling (`OnRejected`), written and tested deliberately. The earlier draft of this README assumed the header came for free; that was wrong.
- No client IP is needed, so no forwarded-header trust. A per-IP limit is not proposed: whether the ingress appends or preserves a client-supplied `X-Forwarded-For` is **UNVERIFIED**, and trusting arbitrary forwarded headers lets a client choose its own identity.
- Unchanged by it: the BCrypt work factor, the timing protection, JWT behavior and the 200/400/401 responses.

**Regression risks.** Five existing integration test files combine parallel work with logins (`CollectionApiTests`, `CorrelatedLoggingTests`, `HostIsolationTests`, `RefreshTokenApiTests`, `TracingTests`), so the test host would need a high limit. A time-based limiter would not work with the fake clock; the concurrency limiter has no time dependence.

**Deterministic tests to add with it.**
1. Hold the only permit with a request that is blocked on a gate (a test-controlled task), then send a second login: it gets 429, with `Retry-After` only if `OnRejected` sets it. Release the gate: the next login succeeds. No sleeps and no real time.
2. A single login still returns exactly the existing 200, 400 and 401 responses (the current suite unchanged).
3. `/health` and `GET /api/quotes` return 200 while the permit is held.
4. An invalid limit configuration stops startup.
5. Mutation check: removing `.RequireRateLimiting("login")` must make test 1 fail.

## 9. Database (temporary, approved)

`ConnectionStrings__DefaultConnection=Data Source=/tmp/quotes.db`, because the non-root user cannot write to `/app` (**VERIFIED** locally: file created, owned by `app`). **This is not a production persistence solution:**
- The file is lost on restart, redeployment and scale-to-zero.
- Every replica would have its own copy, so max replicas is 1.
- Azure Files is not used: SMB file locking does not suit SQLite, and it adds cost.
- No other database or storage service is introduced.

## 10. Scaling and probes

Min replicas 0, max 1, HTTP concurrency rule of 10. A cold start after idle takes extra time and resets the database. Probes (all `GET /health` on 8080): startup every 5 s with 10 failures allowed (50 s before restart); liveness every 30 s with 3 failures (90 s); readiness every 10 s with 3 failures. The app listened within about a second locally, migrations included (**VERIFIED locally**). Probe behavior on Container Apps is **UNVERIFIED** until deployed.

## 11. Logging

The environment's logging destination is `azure-monitor` with no diagnostic setting and no workspace (Piece 3), so nothing is stored. No logging service is created. Live commands, to run only after a deployment:

```text
az containerapp logs show -n quotes-api -g thinkschool-rg --type system --tail 100
az containerapp logs show -n quotes-api -g thinkschool-rg --type console --tail 100 --format text
az containerapp revision list -n quotes-api -g thinkschool-rg -o table
az containerapp replica list -n quotes-api -g thinkschool-rg -o table
```

Limits: these show a short live tail only; when the app is scaled to zero there is no replica and no console log; once the app stops there is no history. Before committing any log output, redact subscription and tenant GUIDs, email addresses, IP addresses and any request detail. The `--tail` range is 0 to 300 (**VERIFIED** from the CLI help).

## 12. Cost (VERIFIED from Azure's public retail price API, list prices, USD)

| Item | Price |
|---|---|
| Container Registry Basic, Central India | 0.1666 per day (about 5 per 30 days) |
| Container Apps active vCPU / idle vCPU | 0.000024 / 0.000003 per second |
| Container Apps requests | 0.40 per million |

The subscription is a **Free Trial with the spending limit on** (**VERIFIED**), so it runs on credit. The remaining credit could not be read (**UNVERIFIED**). With min replicas 0 there is no idle compute charge, and the monthly free grants (180,000 vCPU-seconds, 360,000 GiB-seconds, 2 million requests) should cover this use. The registry is the one standing cost. This is not a guarantee: your billing currency and rates may differ.

## 13. Safety rules and future cleanup

- **Never run `azd down` or `azd down --force` for this project.** `azd down` may delete the **entire `thinkschool-rg` resource group**, which also holds the Piece 3 environment `thinkschool-env`. The group is shared with earlier work, so this would destroy it. `--force` only removes the confirmation.
- The template deploys only into `thinkschool-rg`; the allowed-value guard rejects any other group.
- `.azure/quotes-local-check` is a throwaway local `azd` environment from an experiment. It is git-ignored, untouched and must never be used for deployment. `quotes-api-day5` is the default (**VERIFIED**).

**Future cleanup of Piece 4 resources only (NOT executed; every deletion needs its own review and approval).** Piece 4 creates four resources:

| Resource | Tagged `assessment=day5-piece4`? | Found by the tag query? |
|---|---|---|
| Container App `quotes-api` | yes | yes |
| Container Registry `thinkschoolkavinacr` | yes | yes |
| Managed identity `id-quotes-api` | yes | yes |
| AcrPull role assignment (on the registry) | **no** (role assignments cannot be tagged) | **no** |

So the tag query finds three of the four. List first and review the result by hand:

```text
az resource list -g thinkschool-rg --tag assessment=day5-piece4 -o table
az role assignment list --scope <registry resource ID> --query "[].{role:roleDefinitionName,type:principalType}" -o table
```

Only after review and approval, delete the three tagged resources one at a time, never by group. Deleting the registry removes the role assignment scoped to it (**INFERRED**); deleting the identity first would leave an orphaned assignment to remove. Do not delete `thinkschool-rg` or `thinkschool-env`.

## 14. Independent reviews (GitHub Copilot) and resolution of findings

**Source and limits.** The scores and finding descriptions are **USER-PROVIDED**. I did not see either Copilot report; this section and `evidence/17` are my record of what Kavin told me, not the Copilot reports. Copilot's shell execution was blocked in the first review, so it ran no commands. For the second review its limits are: it read `azd` from the main branch rather than the installed 1.40.2, and I do not know what else it ran.

| Review | Overall | Verdict |
|---|---|---|
| First | 79/100 (0 critical, 1 high, 4 medium, 11 low) | Conditional go |
| Second | 82/100 (architecture 86, security 81, reliability 77, cost 86, compliance 84) | Conditional go, six new findings N1–N6 |

### 14.1 Original findings (IDs and meanings as given by Kavin)

| ID | Original severity | Meaning | Resolution | Status |
|---|---|---|---|---|
| H1 | High | `azd down` can delete the entire resource group | Never-run rule, cleanup procedure, section 13 (nothing executed) | Mitigated by documentation |
| M1 | Medium | Missing or incorrect `AZURE_RESOURCE_GROUP` | Set to `thinkschool-rg`, checked against live Azure, enforced by the `@allowed` parameter, scope check in section 6 | Resolved |
| M2 | Medium | Health probes missing from the initial deployment | Redesign: no placeholder; the app is created from a real image with probes in its first revision | Resolved in the template; probe behavior unverified until deployed |
| M3 | Medium | Anonymous BCrypt login without rate limiting | Accepted limitation for this temporary deployment, future limiter documented (section 8) | **Open, accepted** |
| M4 | Medium | Missing assessment evidence | `Day5/piece4/evidence/` (19 files) and this README | Resolved |
| L3 | Low | Plain Container Apps secret and privileged access risk | The signing key is a Container Apps secret (readable by anyone with enough access to the app, such as the Owner deploying it), not Key Vault. Key Vault is deferred (needs approval; adds a resource). The key lives only in the git-ignored `azd` environment and is never printed | **Open, accepted** for the assessment |
| L6 | Low | Global registry name availability | `az acr check-name` returned available (`evidence/13`, `19`). Names are first come first served, so availability can change; it is rechecked before step 3 | Resolved at check time |
| L11 | Low | AcrPull permission propagation delay | Role created in stage 1, minutes before the app pulls; bounded retry procedure in section 6; admin user stays off | Mitigated; timing unverified |

**Findings whose original wording I do not have** (kept from my earlier reading of Kavin's Phase 2.1 grouping, topic only, **not confirmed against the review text**): L1 region configuration (guard added), L2 JWT key validation (44-character floor, 48 decoded bytes checked without printing, app validates at startup), L4 logging (commands and limits in section 11), L5 temporary SQLite (documented, unchanged), L7 placeholder must not receive the secret (placeholder removed), L8 tags (added to new resources only), L9 security headers (deferred, documented), L10 git housekeeping (duplicate `.azure` line removed). Please correct any of these against the original report.

### 14.2 Second review: new findings

| ID | Finding | Resolution | Status |
|---|---|---|---|
| N1 | Use azd-native publishing; manual SDK publishing only as fallback | Section 6 rewritten; fallback uses `-r linux-x64`. Compatibility partly verified, build and push unverified | Resolved in documentation; unverified until step 4 |
| N2 | Inaccurate image naming comment in `azure.yaml` | Comment corrected (`azure.yaml`, section 4); no overrides added | Resolved |
| N3 | Build evidence descriptions blurred local and real builds | Section 7.1 table separates `azd package`, failed `azd publish`, local builds and unverified registry publishing | Resolved |
| N4 | Scope is a parameter, not the actual group | What-if resource IDs verified in `thinkschool-rg` for both stages; explicit pre-check added; Bicep `assert` not used | Mitigated |
| N5 | Cleanup documentation inaccurate | Section 13 rewritten (RG deletion risk, 3 tagged plus 1 untagged resource, individual approval) | Resolved |
| N6 | Finding mappings and summary wrongly presented | This section and `evidence/17` rewritten with the original IDs and clear provenance | Resolved |

## 15. Verified, inferred and unverified (summary, after deployment)

**Verified (sections 6a, 6b):** Stage 1 and Stage 2 results; `azd` publish, build, push and variable population; live `/health` 200, `GET` 200, unauthorized `POST` 401, HTTP to HTTPS redirect; one healthy revision with all three probes; secret by reference and managed-identity pull; resources, registry settings and `thinkschool-env` preserved; Bicep clean; 684 tests passed before deployment (no source changed since); `QuotesApi/` and pieces 1–3 identical to `origin/main`; no secret-shaped content in repo files (`evidence/18`).

**Inferred:** that deleting the registry removes its role assignment; that the JWT key value is correct (the app starts and validates it at startup, and the key itself was never read).

**Unverified:** scale-to-zero and cold start; whether `azd` passes a runtime identifier; `X-Forwarded-For` handling; remaining free-trial credit; any authorized endpoint (no user exists).

## 16. Deployment verdict

**DEPLOYED AND VERIFIED** for the assessment: live HTTPS URL, `/health` returns 200, unauthorized `POST` returns 401, healthy single revision with probes, secret by reference, managed-identity image pull. It is **not production-ready**: ephemeral SQLite, no login rate limiting, plain Container Apps secret, no retained logs. Nothing has been committed or pushed.

## 17. Evidence index (`evidence/`)

| File | Content |
|---|---|
| 01 | `azd` and Azure CLI versions |
| 02 | `azd init --from-code`: detected the .NET service, then failed on a prompt |
| 03 | `azd init --minimal`: success |
| 04 | Provider registration (part transcribed, part fresh check) |
| 05 | Bicep build and lint |
| 06 | `azd package`: no container built |
| 07 | Three `azd publish` attempts that stopped at registry login |
| 08 | Local equivalent container builds (not `azd` builds) |
| 09 | Local runtime check of the local-equivalent image |
| 10 | `azd provision --preview`, empty-image stage (Phase 2.1; re-run in 2.3 with the same result) |
| 11 | Azure what-if, both stages |
| 12 | Negative validation tests |
| 13 | Registry name availability |
| 14 | Resource group, environment and `azd` environment verification |
| 15 | Release build and 684 tests |
| 16 | `azd provision --preview`, image-set stage |
| 17 | Copilot reviews: user-provided summary and limits |
| 18 | Secret scan |
| 19 | Phase 2.3 read-only preflight |
| 20 | Stage 1 `azd provision` output |
| 21 | Stage 1 resource verification |
| 22 | `azd publish` output, image reference, registry tags |
| 23 | Stage 2 preview and what-if, with the two Modify entries assessed |
| 24 | `azd up` output |
| 25 | Live verification: curl, revision, config, probes, secret names, preserved resources |
| 26 | Application console and system logs |
| 27 | Screenshot: `/health` in a browser on the live HTTPS URL, page body `Healthy` (`27-live-health-redacted.png`) |
| 28 | Screenshot: `curl.exe -i https://<APP-DOMAIN>/health` returning `HTTP/1.1 200 OK` and `Healthy` (`28-curl-health-redacted.png`) |
| 29 | Screenshot: Azure portal overview of Container App `quotes-api` in `thinkschool-rg`, Running, Central India, environment `thinkschool-env`, tags `assessment: day5-piece4` and `azd-env-name: quotes-api-day5` (`29-azure-container-app-redacted.png`) |

The screenshots (27 to 29) were taken by Kavin after deployment. The unique label of the app's default domain (`gentleground-<hash>`) is covered with black boxes in the committed `-redacted` copies; the subscription ID was already hidden in screenshot 29. The unredacted originals are kept locally, not committed. Apart from that, evidence was redacted: GUIDs (subscription and tenant), email addresses and tenant domains are replaced with `<…-REDACTED>` markers. The signing key never appeared in any output.
