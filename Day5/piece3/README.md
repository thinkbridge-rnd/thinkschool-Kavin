# Day 5 Piece 3: Azure Container Apps environment

> **Attempt 2 (mentor feedback).** Part A below is new. **Part B (the original sections 1 to 11 and the limitations) is preserved unchanged** as the Attempt 1 submission. Where Part A and Part B disagree, Part A is newer: Part B was written before Piece 4 deployed `quotes-api`, so statements such as "this piece creates no container app" and "exactly one resource in the group" described the state on 2026-12-11 and are no longer current.

# Part A: Attempt 2

## A1. Mentor feedback resolution

| Mentor finding | Status | Evidence |
|---|---|---|
| Resource group creation in `centralindia`: reported successful | Confirmed again | Current `az group show` (`20`), Activity Log `resourcegroups/write` **Succeeded** (`27`) |
| Environment: verified, but **successful creation output is missing** | **Partly resolved.** The original terminal output of the create command is unrecoverable (PSReadLine stores no output). Azure's own record of the successful creation is recovered instead | Activity Log: `managedEnvironments/write` Started, Accepted, 7 `Running` polls, **Succeeded** (`27`); command history (`30`); provider registration events (`29`) |
| `az containerapp env show`: reported successful | Re-run today, exit 0 | `21` |
| Understanding of environments, revisions, scaling | Explained and tied to the live app | A4, A5 |
| Understanding of ingress, target port, autoscale flags | Explained with the verified CLI flag names and a clearly labelled, **not executed** example | A5, A6 |

## A2. Original creation: what could and could not be recovered

**Not recoverable:** the original terminal output of `az group create` and of the successful `az containerapp env create`. PowerShell's history file keeps commands only, and the terminal scrollback is gone. I am not reconstructing it. No screenshot or log of it exists in the repository.

**Recovered (genuine):**

1. *Command history* (`evidence/30`, commands only, no output, no timestamps). The sequence Kavin typed, in order:
   `az group create` → `az containerapp env create` (the one that failed, section 4 of Part B) → `az provider show Microsoft.App` → `az provider register --namespace Microsoft.App --wait` → `az provider register --namespace Microsoft.OperationalInsights --wait` → two `az provider show` checks → `az containerapp env list -g thinkschool-rg -o table` → **`az containerapp env create` again** → `az containerapp env show --query properties.provisioningState` → `az containerapp env show -o json`. This fills the gap Part B recorded as "the exact recovery sequence was not captured". It shows the second `env create` was a plain re-run of the same command after the provider registration.
2. *Azure Activity Log* (retained 90 days, so it was still available on 2026-12-15). Times are UTC, caller redacted. The Activity Log records Azure operations, not the CLI text, so it corroborates the history but does not prove which command issued each event.

| UTC time, 2026-12-11 | Event (scope) | Status | Evidence |
|---|---|---|---|
| 06:51:29 / 06:51:30 | `Microsoft.Resources/subscriptions/resourcegroups/write`, `thinkschool-rg` | Started / **Succeeded** (substatus `Created`) | `27` |
| 06:51:42 | `Microsoft.App/register/action` (subscription) | Started, Succeeded | `29` |
| 06:55:41 | `Microsoft.App/register/action` again | Started, Succeeded | `29` |
| 06:57:00 / 06:57:02 | `Microsoft.App/managedEnvironments/write`, `thinkschool-env` | Started / Accepted (`Created`) | `27` |
| 06:57:19 to 06:58:57 | `managedEnvironments/read`, 7 events | Running (the CLI polling) | `27` |
| 06:59:14 | `managedEnvironments/write`, `thinkschool-env` | **Succeeded** | `27` |

The environment's own `systemData.createdAt` is `2026-12-11T06:57:00.88Z` (`21`), which matches the `Started` event. There is exactly one `managedEnvironments/write` in the log, so the environment was created once, about 5 minutes after the first (failed) attempt and after the provider registration. That fits the earlier reading (registration lagged, then the re-run succeeded). **The cause of the first failure is an inference, not an observed fact:** the log shows the register events and the later successful write, but the failed first attempt left no `managedEnvironments/write` event of its own, so the cause is not proven.

**Historical versus current.** Everything in the table above is historical (what happened on 2026-12-11). Everything in A3 is current state, read on 2026-12-15.

## A3. Current Azure verification (read-only, 2026-12-15)

Commands run, all exit 0. Nothing was created, changed, redeployed or called. I did **not** send a request to the app's URL, because that would wake a scaled-to-zero replica (a start, and possibly a cost).

```text
az group show -n thinkschool-rg -o json                                   -> evidence/20
az containerapp env show -n thinkschool-env -g thinkschool-rg -o json     -> evidence/21
az containerapp show -n quotes-api -g thinkschool-rg -o json              -> evidence/22
az containerapp revision list -n quotes-api -g thinkschool-rg -o json     -> evidence/23
az containerapp ingress show -n quotes-api -g thinkschool-rg -o json      -> evidence/24
az containerapp ingress traffic show -n quotes-api -g thinkschool-rg -o json -> evidence/25
az containerapp replica list -n quotes-api -g thinkschool-rg -o json      -> evidence/26  (output: [])
az monitor activity-log list ...  (group scope and subscription scope)    -> evidence/27, 29
```

| Item | Verified value | Evidence |
|---|---|---|
| Resource group | `thinkschool-rg`, location `centralindia`, `Succeeded` | `20` |
| Environment | `thinkschool-env`, `Central India`, `Succeeded`, mode `WorkloadProfiles` | `21` |
| Workload profile (environment) | one profile: `Consumption` | `21` |
| App | `quotes-api`, `provisioningState: Succeeded`, `runningStatus: Running`, `workloadProfileName: Consumption` | `22` |
| App to environment | `managedEnvironmentId` ends in `managedEnvironments/thinkschool-env` | `22` |
| Revision mode | `Single` | `22` |
| Revisions | one: `quotes-api--0000001`, `active: true`, `provisioningState: Provisioned`, `healthState: Healthy`, created `2026-12-11T11:08:49Z` | `23` |
| Latest / latest ready revision | both `quotes-api--0000001` | `22` |
| Traffic | `latestRevision: true`, weight `100` (one rule; no labels) | `24`, `25` |
| Ingress | `external: true`, `transport: Auto`, `allowInsecure: false` | `24` |
| Target port | `8080` | `24` |
| Replicas | min `0`, max `1` | `22`, `23` |
| Scale rule | one rule: `http-concurrency`, type `http`, `concurrentRequests: "10"` | `22`, `23` |
| Other scale values (app level) | `pollingInterval: 30`, `cooldownPeriod: 300` | `22` |
| Revision runtime state | `replicas: 0`, `runningState: ScaledToZero` | `23` |
| Replica list | empty, consistent with scaled to zero at the time of the query | `26` |
| Container resources | 0.25 vCPU, 0.5 Gi memory | `23` |
| Probes | Liveness, Readiness and Startup, all `GET /health` on port `8080` | `23` |
| Secrets | `jwt-signing-key` and `appinsights-connection-string` are referenced with `secretRef`; the JSON holds names only, no values | `22`, `23` |
| Environment public access | `publicNetworkAccess: Enabled`, no virtual network | `21` |

**Redaction.** Subscription ID, GUIDs (managed identity client and principal IDs), account email, `customDomainVerificationId`, the environment default domain and every IP address were replaced with `<...-REDACTED>` markers before saving. Nothing else was edited. The only raw copies are in a temporary folder outside the repository. No token, key or connection string appeared in any output, and none was committed.

## A4. Concepts, tied to the Quotes API

Sources: Microsoft Learn pages read on 2026-12-15 (links in A7) and `az containerapp create --help` on the installed CLI (azure-cli 2.94.1, `evidence/28`).

1. **Resource group.** A logical container for Azure resources that share a lifecycle, permissions and cost view; deleting it deletes everything in it. `thinkschool-rg` (`centralindia`) now holds the environment, the app, the registry and the managed identity (the Activity Log shows them being created in the same group).
2. **Container Apps environment.** Microsoft: "a secure boundary around one or more container apps and jobs"; apps in it share the virtual network and write logs to the same logging destination. Use separate environments to isolate teams or test from production. `thinkschool-env` is a workload-profiles environment with the `Consumption` profile, public network access and `azure-monitor` as the logging destination (`21`).
3. **Container app.** The deployable unit: containers, ingress, scale rules and secrets. `quotes-api` is one container, 0.25 vCPU / 0.5 Gi, with health probes on `/health` (`22`, `23`).
4. **Immutable revisions.** A revision is an immutable snapshot of the app's `template`. Changing the template (image, env vars, scale rules, revision suffix) creates a new revision. Changing application-level settings (ingress on/off, traffic weights, labels, revision mode, secret values) does not. Revisions are named `<app>--<suffix>`. `revision list` returned only `quotes-api--0000001` (`23`); I did not list inactive revisions, so I make no claim about earlier revisions. Note the practical consequence: editing the scale rules of `quotes-api` would create `0000002`.
5. **Single versus multiple revision mode.** `single` is the default (`--revisions-mode`, confirmed in the CLI help): the latest revision gets all traffic and old revisions are deprovisioned. `multiple` keeps several revisions active and allows traffic weights. **`quotes-api` is in `Single` mode**, so traffic splitting, blue-green and canary are not currently possible on it without switching the mode.
6. **Blue-green deployment.** Per the Microsoft procedure: create the app with `--revisions-mode multiple` and a deterministic `--revision-suffix`; label the live revision `blue` at 100%; deploy the new revision labelled `green` at 0% (it is reachable on its own label URL for testing); switch with `az containerapp ingress traffic set --label-weight blue=0 green=100`; roll back by setting it back to `blue=100 green=0`. All traffic moves at once, and rollback is a single command.
7. **Canary deployment.** The same weights mechanism, used gradually: for example `--revision-weight <old>=90 <new>=10`, watch errors and latency, then raise or roll back. Microsoft's traffic-splitting page describes this as phasing in a revision and as A/B testing; it does not use the word "canary", so "canary" here is my term for that pattern. Requires multiple revision mode.
8. **External versus internal ingress.** `external`: exposed through the environment's inbound IP and reachable from outside if the environment has a public inbound IP and public network access (true for `thinkschool-env`, `21`). `internal`: the app's FQDN is reachable only from inside the same environment. The environment's accessibility is fixed at environment creation. `quotes-api` is `external: true` (`24`), and HTTP on port 80 is redirected to HTTPS (Microsoft); `allowInsecure` is `false`.
9. **Target port versus the container's listening port.** `--target-port` is the port **inside the container** that ingress forwards to; it must equal the port the app actually listens on. Microsoft's ingress page only shows the flag in examples, so this "must match" rule is my technical understanding, supported here by the running app: the .NET image listens on `8080` (`ASPNETCORE_HTTP_PORTS=8080`, Piece 2), the target port is `8080` (`24`) and the `/health` probes on `8080` report `Healthy` (`23`). A mismatch would give a running container that never answers through ingress.
10. **Minimum and maximum replicas.** `--min-replicas` / `--max-replicas`. Microsoft's defaults: min `0` (range 0 to 1000), max `10` (range 1 to 1000). `quotes-api` overrides the max: **min 0, max 1** (`22`). Max 1 means the HTTP rule can only move the app between 0 and 1 replica, never 2 or more. My inference (not verified in the app code review for this piece): that suits the per-replica SQLite file `Data Source=/tmp/quotes.db` (`23`), because two replicas would hold two different databases.
11. **HTTP and event-driven autoscaling.** Scaling is driven by KEDA. The HTTP rule scales on concurrent requests per replica (Microsoft: default 10; computed from the last 15 seconds). The TCP rule uses concurrent connections. Custom rules use any KEDA scaler, for example an Azure Storage queue, with `--scale-rule-metadata` and `--scale-rule-auth`. For custom rules the polling interval defaults to 30 seconds and the cooldown to 300 seconds (the app-level values `30` and `300` appear in `22`). `quotes-api` has one HTTP rule: `http-concurrency`, `concurrentRequests: 10`.
12. **Scale to zero and cold starts.** With min replicas `0` and no traffic the app runs no replica and is not billed replica usage charges (Microsoft). That does not make the whole deployment free: other Azure resources, such as the container registry, Application Insights or Log Analytics data, and outbound data, can still incur costs; the revision shows `replicas: 0` / `ScaledToZero` right now (`23`). The first request afterwards must start a replica (pull image, start the .NET process, pass the startup probe) before it can be answered. Microsoft publishes no cold-start latency figure and **I did not measure one**. What the config does allow: the startup probe tolerates up to 10 failures at 5 s intervals (`23`), so up to about 50 s of start-up before the replica is considered failed. Setting `--min-replicas 1` keeps one replica running, which reduces scale-from-zero cold starts, but it does not eliminate all startup delays: a new revision, a restarted or replaced replica, or scale-out beyond the first replica still has to start a container and pass the startup probe. It also costs an always-running replica.
13. **Container Apps versus App Service.** Microsoft's comparison page says Container Apps is "optimized to run general purpose containers, especially for applications that span many microservices", is powered by Kubernetes, Dapr, KEDA and Envoy, and gives no direct access to the Kubernetes API; App Service is "optimized for web applications" and is "an ideal option" for building web apps. The finer points in the Part B table (billing model, slots versus revisions) are general knowledge, not from that page. For Quotes API: one container, bursty low traffic, scale-to-zero accepted, so Container Apps fits; App Service would fit if slots and no container registry were the priority.

## A5. The flags, verified against the installed CLI

Verified with `az containerapp create --help` on azure-cli 2.94.1 (full text: `evidence/28`) and the Microsoft Learn scaling page. All eight flag names exist exactly as written; short aliases in the help: `--srn`, `--srt`, `--srm`.

| Flag | Meaning (from CLI help) | Example | Quotes API today |
|---|---|---|---|
| `--ingress external` | Ingress type; allowed values `external`, `internal` | `--ingress external` exposes the app through the environment's public inbound IP | `external` (`24`) |
| `--ingress internal` | Same flag, internal value: reachable only inside the environment | `--ingress internal` for a back-end API only other apps in `thinkschool-env` should call | not used |
| `--target-port` | "The application port used for ingress traffic" | `--target-port 8080` for an ASP.NET Core image with `ASPNETCORE_HTTP_PORTS=8080` | `8080` (`24`) |
| `--min-replicas` | Minimum number of replicas | `--min-replicas 0` allows scale to zero; `1` keeps one warm | `0` (`22`) |
| `--max-replicas` | Maximum number of replicas | `--max-replicas 1` caps the app at one replica | `1` (`22`) |
| `--scale-rule-name` | Name of the scale rule | `--scale-rule-name http-concurrency` | `http-concurrency` (`22`) |
| `--scale-rule-type` | Type of rule; **default `http`**; others e.g. `tcp`, `azure-queue` or any KEDA scaler | `--scale-rule-type azure-queue` | `http` (`22`) |
| `--scale-rule-metadata` | Scaler metadata as `key=value` pairs (space separated) | `--scale-rule-metadata "queueName=foo" "queueLength=5"` | not used; the HTTP rule uses `--scale-rule-http-concurrency 10` instead (`concurrentRequests` in `22`) |

Related flags seen in the same help: `--scale-rule-http-concurrency` (alias `--scale-rule-tcp-concurrency`; only for `http` and `tcp` rules), `--scale-rule-auth` (secret references for a custom scaler), `--revisions-mode` (`multiple`, `single`; default `single`), `--revision-suffix`, `--transport`.

### Illustrative command (NOT EXECUTED)

This was **not run**. It would create a new, second app and is shown only to demonstrate how the flags combine. The image, registry and storage values are placeholders, not real resources; `quotes-api` already exists and I am not redeploying it.

```powershell
# EXAMPLE ONLY. NOT EXECUTED. Placeholders: <registry>, <image>, <storage-account>.
az containerapp create `
  --name quotes-api-example `
  --resource-group thinkschool-rg `
  --environment thinkschool-env `
  --image <registry>.azurecr.io/<image>:<tag> `
  --ingress external `
  --target-port 8080 `
  --min-replicas 0 `
  --max-replicas 1 `
  --scale-rule-name http-concurrency `
  --scale-rule-type http `
  --scale-rule-http-concurrency 10

# EXAMPLE ONLY. NOT EXECUTED. A custom event-driven rule, adapted from the CLI help text:
#   --scale-rule-name queue-based-autoscaling `
#   --scale-rule-type azure-queue `
#   --scale-rule-metadata "accountName=<storage-account>" "queueName=foo" "queueLength=5" `
#   --scale-rule-auth "connection=<secret-name>"
```

## A6. What was and was not demonstrated

Demonstrated with evidence: the creation events (A2), the current configuration (A3) and the flag names (A5).

**Not performed, and not claimed:** no blue-green deployment, no canary or traffic split, no autoscaling experiment, no cold-start measurement, no multiple revisions. The app has one revision at 100% traffic in `Single` mode (`23`, `25`). I did not exercise or measure scaling because that would need traffic, a revision change or a mode change, all excluded by the safety scope.

## A7. Official references (read 2026-12-15)

- Environments: <https://learn.microsoft.com/en-us/azure/container-apps/environment>
- Revisions: <https://learn.microsoft.com/en-us/azure/container-apps/revisions>
- Scaling: <https://learn.microsoft.com/en-us/azure/container-apps/scale-app>
- Ingress: <https://learn.microsoft.com/en-us/azure/container-apps/ingress-overview>
- Traffic splitting: <https://learn.microsoft.com/en-us/azure/container-apps/traffic-splitting>
- Blue-green: <https://learn.microsoft.com/en-us/azure/container-apps/blue-green-deployment>
- Compare options: <https://learn.microsoft.com/en-us/azure/container-apps/compare-options>
- CLI: `az containerapp create --help`, azure-cli 2.94.1 (`evidence/28`)

## A8. Attempt 2 evidence files

| File | What it is |
|---|---|
| `20-attempt2-az-group-show-redacted.json` | Current resource group |
| `21-attempt2-az-containerapp-env-show-redacted.json` | Current environment |
| `22-attempt2-az-containerapp-show-redacted.json` | Current app (configuration, scale, ingress) |
| `23-attempt2-az-containerapp-revision-list-redacted.json` | Revisions, runtime state, template |
| `24-attempt2-az-containerapp-ingress-show-redacted.json` | Ingress and target port |
| `25-attempt2-az-containerapp-ingress-traffic-show.json` | Traffic distribution |
| `26-attempt2-az-containerapp-replica-list.json` | Replicas (empty) |
| `27-attempt2-activity-log-creation-events-redacted.json` | Resource group and environment creation events (12 events) |
| `28-attempt2-az-containerapp-create-help.txt` | Installed CLI help |
| `29-attempt2-activity-log-provider-register-redacted.json` | `Microsoft.App` register events |
| `30-attempt2-original-command-history-excerpt.txt` | Original command sequence (commands only) |

## A9. Remaining limitations

- The original terminal output of the creation commands cannot be recovered. The Activity Log and the command history are the substitute, and the Activity Log is not a transcript of the CLI.
- The failed first `env create` left no event of its own, so the account of it still rests on Kavin's two error lines (Part B, section 4) plus the register events.
- Scaling, revisions, traffic splitting and cold starts are explained from documentation and read-only configuration, not exercised.
- The replica list was empty at one moment; I did not watch scaling over time.
- Cold-start duration is unmeasured. The 50 s figure is the startup-probe budget, not an observed time.
- The App Service comparison beyond Microsoft's one-line descriptions is general knowledge.
- Activity Log entries expire after 90 days, so this evidence cannot be regenerated after about 2027-03-11.

---

# Part B: Attempt 1 (original submission, preserved unchanged)

## 1. Objective

Provision an Azure Container Apps environment and verify it, so the Piece 2 image (`quotes-api:0.1.0`) has somewhere to run later. This piece creates **no container app** and deploys nothing. It documents the verified environment, the concepts the next piece needs, and the costs.

## 2. Assessment commands

The Thinkschool assessment prescribes exactly these three commands:

```text
az group create -n thinkschool-rg -l centralindia

az containerapp env create -n thinkschool-env -g thinkschool-rg -l centralindia

az containerapp env show -n thinkschool-env -g thinkschool-rg -o json
```

| Command | Status in this repository |
|---|---|
| `az group create …` | **Assignment-prescribed.** Its original execution output was not captured. The result is verified independently: `az group show` reports `Succeeded` in `centralindia` (`evidence/10`, screenshot `01`). |
| `az containerapp env create …` | **Assignment-prescribed**, attempted by Kavin. It timed out on the provider registration (section 4). The exact successful recovery sequence was not captured, so no output of a successful create is included. The resulting environment is verified independently (`evidence/11`). |
| `az containerapp env show …` | **Assignment-prescribed**, and I executed it (exit 0). The full output is committed, redacted, as `evidence/11-az-containerapp-env-show-redacted.json`. |

I did not run either creation command in this session and I did not run them again.

## 3. Verified state (read-only commands)

I created none of these resources. The environment was provisioned by Kavin outside this session. I only ran read-only `az ... show` and `list` commands against it, and the CLI exit code of each was 0.

| Item | Value | Evidence |
|---|---|---|
| Resource group | `thinkschool-rg`, `centralindia`, `Succeeded` | `10-…json`, screenshot `01` |
| Environment | `thinkschool-env`, `Central India`, `Succeeded` | `11-…json`, screenshot `02` |
| Environment mode | `WorkloadProfiles` | `11` |
| Workload profile | one profile: `Consumption` (type `Consumption`, FIPS off) | `11`, screenshot `03` |
| Logging destination | `azure-monitor` (no Log Analytics workspace configured) | `11`, screenshot `03` |
| Public network access | `Enabled` | `11` |
| Dapr / KEDA versions | `1.16.4-msft.15` / `2.20.2` | `11` |
| Virtual network, zone redundancy, mTLS | none, `false`, `false` | `11` |
| Resource provider `Microsoft.App` | `Registered` | `12-…json` |
| Resources in `thinkschool-rg` | exactly one: the environment | `13-…json` |

### Commands: assignment versus independently executed

| Purpose | Command | Source |
|---|---|---|
| Create the resource group | `az group create -n thinkschool-rg -l centralindia` | Assignment-prescribed; original execution output not captured. The group is verified by `evidence/10`. |
| Create the environment | `az containerapp env create -n thinkschool-env -g thinkschool-rg -l centralindia` | Assignment-prescribed; run by Kavin, not by me. Output excerpts are user-provided (section 4). |
| Show the environment | `az containerapp env show -n thinkschool-env -g thinkschool-rg -o json` | Assignment-prescribed. Executed by me (exit 0, `evidence/11`). Kavin ran partial `--query` forms of it for the screenshots. |
| Show the resource group | `az group show -n thinkschool-rg -o json` | Executed by me (exit 0, `evidence/10`) |
| Check the provider | `az provider show -n Microsoft.App --query "{namespace:namespace, registrationState:registrationState}" -o json` | Executed by me (exit 0, `evidence/12`) |
| List the group's resources | `az resource list -g thinkschool-rg --query "[].{name:name, type:type, location:location}" -o json` | Executed by me (exit 0, `evidence/13`) |

The three creation and show commands are quoted from the assessment text as supplied by Kavin. The verification commands (`az group show`, `az provider show`, `az resource list`) are mine and are not part of the assessment.

Repository state when this piece started: Piece 2 was already merged into `main` as PR #22 (`7ac4d58`). I created a new local branch, `day5-container-apps-env`, from the verified `origin/main` and removed its upstream so a plain `git push` cannot target `main`. `Day5/piece1/` and `Day5/piece2/` are unchanged.

The three screenshots (`01` to `03`) were taken by Kavin from his own PowerShell terminal. They are partial `--query` views of the same data as the JSON files. I read all three: they show no subscription ID or email address.

## 4. The original registration failure and the recovery

### User-provided account (not independently captured)

The following comes from Kavin's terminal session, which he shared from an earlier conversation outside this repository. I did not see it run and I did not capture it. Only the command and the two error lines were provided, so they are the only parts quoted here. Kavin attempted this command; the exact sequence that led to the successful environment was not captured.

Command (user-provided, the assessment's environment creation command):

```text
az containerapp env create -n thinkschool-env -g thinkschool-rg -l centralindia
```

Error excerpts (user-provided):

```text
CLIInternalError: Timed out while waiting for the Microsoft.App resource provider to be registered.

IndexError: Replacement index 1 out of range for positional args tuple
```

The full traceback, the timestamps, and any commands used afterwards to recover were **not provided and are not documented**. I have not reconstructed them.

### What I independently verified afterwards (read-only)

- `az provider show -n Microsoft.App` reports `registrationState: Registered` (`evidence/12`).
- `az containerapp env show` reports `provisioningState: Succeeded`, and `systemData.createdAt` is `2026-12-11T06:57:00Z` (`evidence/11`).
- `az resource list -g thinkschool-rg` lists exactly one resource, the environment (`evidence/13`).

### Interpretation

The initial `env create` command timed out while waiting for the provider registration, and the CLI then raised an internal error. Subsequent read-only verification showed the provider registered and the environment fully provisioned. The evidence therefore supports the end state, not how it was reached. A plausible reading is that registration continued on Azure's side after the CLI stopped waiting, and the environment was created afterwards. That is an inference, not something I observed.

Provider registration is asynchronous, so a CLI wait can time out while Azure keeps registering. `az provider show -n Microsoft.App --query registrationState` is the read-only way to check it.

## 5. Concepts

**Container Apps environment.** The secure boundary around one or more container apps. Apps in the same environment share the network (virtual network or the default one), the logging configuration, and the platform components (Dapr and KEDA versions shown above). It is the unit that holds workload profiles. This one has no apps yet.

**Revision.** An immutable snapshot of one version of an app. A new revision is created when the app's template changes, for example a new image tag, environment variables, or scale rules. Changes at the app level, such as ingress or traffic weights, do not create one. `--revisions-mode` is `single` by default (only the latest revision is active) or `multiple` (several active at once). The installed CLI's help states the default is `single`.

**Ingress.** The built-in HTTPS entry point to an app. `--ingress external` is reachable from the internet, `internal` only from inside the environment. Without ingress the app is not reachable by HTTP at all. The default transport is `auto`.

**Target port.** `--target-port` is the port **inside the container** that ingress forwards to. For `quotes-api:0.1.0` this must be `8080` (the base image sets `ASPNETCORE_HTTP_PORTS=8080`, see Piece 2). A wrong target port gives a running container that never answers through ingress.

**Autoscaling.** Replica counts are controlled with `--min-replicas` and `--max-replicas` and one or more scale rules (`--scale-rule-*`): HTTP concurrency, TCP concurrency, or any KEDA scaler such as a queue. Scale-to-zero is possible on the Consumption profile. I did not verify the default min/max values in this session, so set them explicitly when creating the app.

**Blue-green deployment.** Needs `--revisions-mode multiple`. The current revision (blue) keeps 100% of production traffic while the new revision (green) is deployed with 0%. Each revision label has its own URL, so green can be tested separately. Switching is moving the production label or traffic weight to green. Rollback is switching back. Microsoft documents this with revisions, traffic weights and labels ([blue-green deployment](https://learn.microsoft.com/en-au/azure/container-apps/blue-green-deployment)).

**Canary deployment.** Same mechanism with traffic splitting: send a small share (for example 10%) to the new revision, watch errors and latency, then raise the share or roll back ([traffic splitting](https://learn.microsoft.com/azure/container-apps/traffic-splitting)). The difference from blue-green: blue-green moves all traffic at once after testing on a separate URL; canary shifts traffic gradually with real users.

## 6. Azure Container Apps versus Azure App Service

This comparison is general knowledge. I did not find or read a Microsoft page that compares them directly in this session, so treat the table as an orientation and check current docs before deciding.

| | Container Apps | App Service |
|---|---|---|
| Unit of deployment | Container image | Code or container, in an App Service plan |
| Scaling | KEDA-based rules, can scale to zero | Plan-based scale out; the plan's instances are always allocated |
| Billing (Consumption) | Per-second resources and requests, with monthly free grants | Per hour for the plan, whether or not the app is busy |
| Releases | Revisions, traffic splitting, labels | Deployment slots with swap |
| Extras | Dapr, jobs, event-driven scalers | Mature web-app features: easy auth, custom domain and certificate wizards |
| Best fit | Microservices, containers, event-driven or bursty load | Conventional web apps and APIs with steady traffic |

For this project: Quotes API is already a container image, and the traffic is low and uneven, so Container Apps with scale-to-zero fits. App Service would be the simpler choice if the team wanted slots and no container tooling.

## 7. `az containerapp create` flags (reviewed)

Source: `az containerapp create --help` for the installed CLI (azure-cli 2.94.1, exit 0), plus the Microsoft Learn pages linked above. I did **not** run `create`.

| Flag | Meaning | For Quotes API |
|---|---|---|
| `--name -n`, `--resource-group -g` | App name and group (required) | `thinkschool-rg` |
| `--environment` | The Container Apps environment | `thinkschool-env` |
| `--image -i` | Container image | A registry image (see below) |
| `--registry-server`, `--registry-identity`, `--registry-username/-password` | Pull from a private registry; managed identity is preferable to passwords | A registry must exist first |
| `--ingress`, `--target-port`, `--transport` | Entry point, container port, protocol | `external`, `8080`, `auto` |
| `--min-replicas`, `--max-replicas` | Scale bounds | Choose explicitly |
| `--scale-rule-name/-type/-http-concurrency/-metadata/-auth` | Autoscale rules | HTTP concurrency |
| `--revisions-mode` | `single` (default) or `multiple` | `multiple` for blue-green or canary |
| `--revision-suffix` | Readable revision name | Optional |
| `--cpu`, `--memory` | Per-container resources | Small values |
| `--env-vars`, `--secrets` | Settings; secrets are referenced as `secretref:` | `Jwt__SigningKey` as a secret, never as plain text |
| `--workload-profile-name -w` | Which profile hosts the app | `Consumption` |
| `--system-assigned`, `--user-assigned` | Managed identity | For registry pull or Key Vault |
| `--yaml` | Full definition from a file | Alternative to flags |
| `--no-wait` | Return immediately | Optional |

One important gap: **the image `quotes-api:0.1.0` exists only in the local Docker daemon.** Container Apps pulls from a registry, so a registry (for example Azure Container Registry) and a push would be needed before deployment. That is outside this piece and no registry exists yet (`13`).

The Piece 2 image needs `Jwt__SigningKey` and a writable `ConnectionStrings__DefaultConnection` (it runs as non-root). The `docker run --tmpfs` mount used in Piece 2 has no equivalent in the `create` flags I reviewed, so the database path and persistence must be decided before deployment: a file database inside the container is lost when a replica restarts.

## 8. Consumption profile and Azure Monitor logging (actual configuration)

- **Workload profile.** The only profile is `Consumption` (`workloadProfileType: Consumption`). Resources are allocated per app, billed by usage, and scale to zero is possible. There are no dedicated profiles, so no fixed-size nodes are running.
- **Logging.** `appLogsConfiguration.destination` is `azure-monitor` and `logAnalyticsConfiguration` is `null`. In this mode the environment does not send logs anywhere by itself. Logs are routed by creating **diagnostic settings** on the environment (to a Log Analytics workspace, storage or Event Hub). None exist yet, so today no app logs would be stored or queryable.
- **Network.** Public network access is enabled, no virtual network, no mTLS, no zone redundancy.
- **Redacted fields.** The environment's `defaultDomain` and `staticIp` are redacted in the committed JSON. They are not needed to show the configuration.

## 9. Cost review

**This is not a guarantee of zero cost.** An empty Consumption environment with no container apps is expected to have no application compute charges, because Consumption billing is per use. Associated services and networking can still incur charges, and I cannot rule out any charge for the environment itself. I did not check an invoice or the Azure pricing calculator, and **I did not capture per-unit rates**, so this section has no price figures. Check Cost Management in the portal.

From Microsoft's billing documentation ([billing](https://learn.microsoft.com/azure/container-apps/billing), [pricing](https://azure.microsoft.com/pricing/details/container-apps/)):

- Consumption billing is per-second resource use (vCPU-seconds and GiB-seconds) plus requests.
- Each subscription gets a monthly free grant: 180,000 vCPU-seconds, 360,000 GiB-seconds and 2 million requests.
- Replicas are billed at a lower idle rate when they are only kept at the minimum count, and at the active rate when starting or serving traffic. Only requests from outside the environment are billable, and health probes are not.

| Risk | Why | Mitigation |
|---|---|---|
| `--min-replicas` greater than 0 | A replica is always running, billed at least at the idle rate | Use 0 or 1 deliberately |
| Log Analytics workspace | Ingestion and retention are billed separately from Container Apps | Add diagnostic settings only when needed, limit retention |
| Azure Container Registry | A registry has its own daily charge | Use the lowest tier that fits |
| Outbound data | Egress is billed after free allowances | Keep traffic regional |
| Forgotten resources | The group keeps billing after the exercise | Delete the resource group when the course ends, after approval |
| Dedicated workload profiles | Billed while allocated | Not used here |

## 10. Evidence files

| File | What it is |
|---|---|
| `01`–`03` `.png` | Kavin's screenshots (resource group, environment table, configuration JSON) |
| `10-az-group-show-redacted.json` | Full `az group show` |
| `11-az-containerapp-env-show-redacted.json` | Full `az containerapp env show` |
| `12-az-provider-show-Microsoft.App.json` | `Microsoft.App` registration state |
| `13-az-resource-list-thinkschool-rg.json` | Resources in the group |

**Redaction.** The raw output contained the subscription ID (twice), the custom-domain verification ID, the account email (`createdBy` and `lastModifiedBy`), the environment's default domain and its public IP address. I replaced them with `<SUBSCRIPTION-ID-REDACTED>`, `<REDACTED>`, `<EMAIL-REDACTED>`, `<DEFAULT-DOMAIN-REDACTED>` and `<PUBLIC-IP-REDACTED>` with `sed` before saving, and the markers are visible in the files. Everything else is the real output. The unredacted copies were kept only in a temporary folder outside the repository. The screenshots contain none of these values.

## 11. Verification commands

```powershell
az group show -n thinkschool-rg -o json
az containerapp env show -n thinkschool-env -g thinkschool-rg -o json
az provider show -n Microsoft.App --query "{namespace:namespace, registrationState:registrationState}" -o json
az resource list -g thinkschool-rg --query "[].{name:name, type:type, location:location}" -o json
```

All four exited 0 when I ran them. They only read, and they print the subscription ID and email, so redact the output before committing it.

## Known limitations

- The original failing command and two error lines are user-provided, not captured here. The full traceback and the recovery commands are unknown, so section 4 is limited to those excerpts and the verified end state.
- The execution output of the resource group creation command was not captured. The command itself is assignment-prescribed (section 2), and the group's `Succeeded` state is verified independently.
- The exact successful recovery sequence for the environment creation was not captured.
- Cost figures and billing defaults were not checked against the pricing calculator.
- The App Service comparison is general knowledge, not a sourced comparison.
- Nothing was deployed, so ingress, scaling and revisions are explained but not exercised.
- Only the Azure CLI view was checked. I did not look at the portal.

## What I learned

- Provider registration is asynchronous. A CLI timeout does not mean registration failed, so check its state before retrying.
- Evidence from `az` contains identifiers (subscription, email, verification ID). Redact before it goes into Git.
- `azure-monitor` as the logging destination means nothing is collected until diagnostic settings are added.
- A container app can only pull from a registry, so a local image is not enough.

## What would break this

- `Microsoft.App` not registered, or a deleted resource group or environment.
- A wrong `--target-port` (must be 8080 for the Piece 2 image).
- Deploying `quotes-api:0.1.0` without pushing it to a registry the app can authenticate to.
- Missing `Jwt__SigningKey` or an unwritable database path in the app configuration.
- Treating `azure-monitor` as if logs were already being stored.
