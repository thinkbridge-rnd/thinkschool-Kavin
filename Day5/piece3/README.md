# Day 5 Piece 3: Azure Container Apps environment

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
