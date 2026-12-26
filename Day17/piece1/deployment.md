# Deployment

All names below are from the existing subscription `Azure subscription 1`, resource group `thinkschool-rg`, region `centralindia`.

## Azure changes made by the agent
| Change | Detail |
|---|---|
| New Container App `quotes-bff` | env `thinkschool-env`, image `thinkschoolkavinacr.azurecr.io/quotes-bff:day17-1`, 0.25 vCPU / 0.5 Gi, min 0 / max 1, external HTTPS ingress, target port 8080, no secrets, no env vars |
| BFF identities | system-assigned (API access); existing `id-quotes-api` attached **only** for ACR pull (registry config uses identity, no username/password) |
| Entra app role assignment | BFF system identity -> `Quotes.Read` on `Quotes API (Day 3)` (see managed-identity.md) |
| `quotes-api` updated | revision 0000003, image `...quotes-api-quotes-api-day5:day17-3`; env added: `EntraId__Enabled`, `EntraId__TenantId`, `EntraId__ClientId`, `EntraId__AllowedClientIds__0` (BFF client ID). Existing secrets (`jwt-signing-key`, `appinsights-connection-string`), registry identity and other env untouched |
| Images pushed to ACR | `quotes-bff:day17-1`; backend `day17-1` (built without `-r linux-musl-x64`, **never deployed**), `day17-2`, `day17-3` |
| SWA `quotes-ui-kavin` | redeployed (Free plan unchanged) |

Nothing was deleted. No registry, environment, database or paid plan was created.

## Backend rollback reference
Before the update the app was revision `quotes-api--0000001`, image tag `azd-deploy-1796987191`
(repository `thinkschool-quotes-api/quotes-api-quotes-api-day5`). Single-revision mode retired the old revisions after
the new one became healthy. Roll back with
`az containerapp update -n quotes-api -g thinkschool-rg --image thinkschoolkavinacr.azurecr.io/thinkschool-quotes-api/quotes-api-quotes-api-day5:azd-deploy-1796987191`
(this also needs the `EntraId__*` env vars removed, or the old image simply ignores the extra policy).

## Persistence (inspected, nothing changed)
The API's connection string is `Data Source=/tmp/quotes.db` with no volume: **ephemeral SQLite**. Each new revision starts empty.
The deployed list was already empty (`[]`) before the update, so no data was lost; this is a known limitation, not fixed here

Data-loss risks: any new revision, restart, scale-to-zero cycle (no longer used: min replicas is now 1) or platform move drops `/tmp`,
including users, quotes and refresh tokens. There are no users in production at all today (the seed user is Development only).
Options (none applied): (1) **Azure SQL Database free offer** (serverless, monthly free allowance; verify eligibility on the free-trial
subscription): the API already supports SQL Server (`Database:Provider=SqlServer`, tested in CI), so this is the recommended lowest-cost
safe option; it needs approval because `Microsoft.Sql` is not registered here and a server, access rules and a connection-string secret must be created.
(2) Azure Files volume for SQLite: cheap, but SQLite file locking over SMB is unreliable, so not recommended.
(3) Keep ephemeral SQLite for the demo: no cost, no durability.

## Build notes
- Docker Desktop was started locally for the BFF image. `az acr build` is **not permitted** on this registry
  (`TasksOperationsNotAllowed`), so images are built locally and pushed with `az acr login`.
- Backend image: `dotnet publish -r linux-musl-x64 -t:PublishContainer ...` (same mechanism as the original azd deploy; Alpine base).
- Frontend: `npx swa deploy ./dist/quotes-ui/browser --app-name quotes-ui-kavin --resource-group thinkschool-rg --env production`
  from `Day13/piece1/quotes-ui`.

## Cost estimate (not verified against the Azure bill)
SUPERSEDED on 26 Dec 2026: both apps now keep one replica warm, about 10 USD per month (performance.md).
Previous estimate: Container Apps Consumption with scale to zero is covered by the monthly free grant for light use (published grant:
180,000 vCPU-seconds, 360,000 GiB-seconds, 2 million requests); SWA Free is $0; the existing ACR Basic and the free-trial credit were
already in use. I did not re-check live pricing during the run, so treat "about $0 incremental" as an estimate.

## CI/CD (`.github/workflows/day17-azure.yml`)
- Runs on push/PR: BFF tests and Angular build + tests (both work without Azure). Actions are pinned to commit SHAs
  (`azure/login` v3.1.1 SHA looked up with the GitHub API).
- `deploy` job: GitHub OIDC (`id-token: write`), no secrets. It is skipped unless repository **variables**
  `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` exist.
- **Resolved:** the deployment identity and variables now exist (see the OIDC section below). The original blocker was the pending GitHub-to-Azure OAuth organisation approval; it was bypassed by a user-assigned managed identity with a federated credential created through the Azure CLI.
- GitHub run on commits df12773 and 429454e: all build/test jobs passed, `deploy` skipped (no OIDC variables at the time).

### GitHub OIDC deployment identity (configured, approved)
| Item | Value |
|---|---|
| Identity | user-assigned managed identity `id-gh-quotes-deploy` (resource group `thinkschool-rg`), client ID `f816003d-1b7a-4f08-8997-e1bfcf5068ef`. A managed identity needs **no Microsoft Graph permissions**, no app registration and no secret. Separate from the runtime identities (`quotes-bff` system identity, `id-quotes-api`) |
| Federated credential | exactly one: `github-main-production`, issuer `https://token.actions.githubusercontent.com`, audience `api://AzureADTokenExchange`, subject `repo:thinkbridge-rnd@161419152/thinkschool-Kavin@1487878274:environment:production` (see the correction below) |
| GitHub environment | `production`, deployment branches restricted to `main` (custom branch policy), so only a job on `main` can obtain a token with that subject |
| Repository variables (IDs, not secrets) | `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` |
| Secrets stored | none |

Role assignments (each on a single resource; nothing on the subscription or resource group):
| Role | Scope | Why |
|---|---|---|
| AcrPush | registry `thinkschoolkavinacr` | push the BFF image |
| Contributor | Container App `quotes-bff` | `az containerapp update` (new revision) |
| Contributor | Static Web App `quotes-ui-kavin` | `swa deploy` (reads the deployment token) |
| Managed Identity Operator | `id-quotes-api` | updating `quotes-bff` re-applies the user-assigned identity it uses for ACR pull |

Not granted: any role on `quotes-api`, the Container Apps environment, the resource group or the subscription; Quotes.Read / Quotes.Write.
The pipeline therefore cannot deploy the backend; backend images are still deployed manually.

**Verification done:** the identity, credential, environment policy, variables and the four role assignments were read back after creation
(`az identity federated-credential list`, `az role assignment list --assignee`, `gh variable list`; the environment's branch policy was confirmed from the API responses when it was created).
**First production deployment (real, 2026-12-25, merge commit `068296a`):**
- Run 1 `deploy` failed at `azure/login` with `AADSTS700213: No matching federated identity record found`. The token GitHub presented had subject
  `repo:thinkbridge-rnd@161419152/thinkschool-Kavin@1487878274:environment:production`, because this organisation issues **immutable-ID subjects** (`owner@ownerId/repo@repoId`). I had configured the name-based subject
  `repo:thinkbridge-rnd/thinkschool-Kavin:environment:production`, which an organisation without that setting would send. My assumption was wrong; the pre-merge credential and role read-back could not catch it,
  because only a real token from `main` shows the actual subject.
- Fix: updated the **same** credential (`github-main-production`) to the subject above, using `az identity federated-credential update`. Still exactly one credential,
  one repository, one environment (`production`, `main` only). No role was added or widened (still the four assignments below).
- Re-ran only the failed job. It passed every step: OIDC login, BFF image build and push (tag = commit SHA), `az containerapp update`, Static Web App deploy.
- Where to see the subject GitHub sends: the failing `azure/login` log prints "Federated token details" including the subject (not a secret).
- Runs on `068296a`: [Day 17 Azure](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/51761857985) (build/test passed; `deploy` failed, then passed on re-run), [CI](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/51761857993) (passed),
  [Day 13 Angular](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/51761857983) (passed).

**CI deployment OIDC vs runtime Managed Identity (two separate things):**
| | CI deployment identity | Runtime identity |
|---|---|---|
| Name | `id-gh-quotes-deploy` (user-assigned) | `quotes-bff` system-assigned identity |
| Used by | GitHub Actions, only in the `deploy` job on `main` | the running BFF container, at request time |
| Credential | short-lived GitHub OIDC token exchanged through the federated credential | token from the Azure platform identity endpoint |
| Can do | push to ACR, update `quotes-bff`, deploy the SWA | call the Quotes API with the `Quotes.Read` app role |
| Cannot do | call the Quotes API, touch `quotes-api`, change the resource group or subscription | change any Azure resource |
| Secrets | none | none |

**Effect to know:** because the variables now exist, a push to `main` that touches `Day17/**`, `Day13/piece1/quotes-ui/**`, `QuotesApi/**` or the workflow file runs the `deploy` job after the build/test jobs. That includes a docs-only change under `Day17/`: it rebuilds and redeploys the BFF and the UI (never `quotes-api`).

**Rollback of the OIDC setup** (commands, `$SUB` = subscription ID):
```
az identity federated-credential delete --identity-name id-gh-quotes-deploy -g thinkschool-rg -n github-main-production --yes
az role assignment delete --assignee 5e4b7c2b-233f-4810-87bc-96573c7d8be6 --all
az identity delete -n id-gh-quotes-deploy -g thinkschool-rg
gh variable delete AZURE_CLIENT_ID; gh variable delete AZURE_TENANT_ID; gh variable delete AZURE_SUBSCRIPTION_ID
gh api -X DELETE repos/thinkbridge-rnd/thinkschool-Kavin/environments/production
```
Removing only the three variables is enough to make `deploy` skip again.

- The BFF test project is not in `QuotesApi.slnx`: `ci.yml` checks that the solution's test projects equal its own list and gates on API
  coverage, so adding it would have changed a working pipeline. The new workflow runs it instead.

## Custom domain
Not configured. `az staticwebapp hostname list` shows no custom hostnames; `Microsoft.Network` is not registered in this subscription
and `az resource list` finds 0 DNS zones, and no domain is owned. `*.azurestaticapps.net` is **not** a custom domain.
When a domain is provided: add a CNAME `www -> wonderful-meadow-0419ae200.4.azurestaticapps.net` at the DNS provider, run
`az staticwebapp hostname set -n quotes-ui-kavin -g thinkschool-rg --hostname www.<domain>` (Azure issues the certificate),
then add `https://www.<domain>` to the BFF CORS origins (`Cors__AllowedOrigins__2` env var).

## Test account for live login (approved)
- **Mechanism:** API setting `TestAccount:Enabled` (default **false**) creates one normal user at startup from `TestAccount:Email` and
  `TestAccount:Password`. It is not registration (no endpoint; `/api/auth/register` is 404), does not use Development mode, has no hard-coded
  credential, validates a password of at least 20 characters, never logs the password or hash, and does not touch JWT or ownership rules
  (same bcrypt hashing, same login, same `can-edit-quotes` and owner checks). Tests: `TestAccountProvisioningTests` (9 cases).
- **Deployed config (revision `quotes-api--0000004`, image `day17-4`):** `TestAccount__Enabled=true`, `TestAccount__Email=day17.test@example.com`,
  `TestAccount__Password=secretref:test-account-password`. The 40-character random password exists **only** as the Container App secret
  `test-account-password`; it is not in Git, logs, screenshots or evidence.
- **Read it (you):** `az containerapp secret show -n quotes-api -g thinkschool-rg --secret-name test-account-password --query value -o tsv`
- **Rotate:** `az containerapp secret set ... --secrets test-account-password=<new>` then restart the revision (new password applies on the next
  start, because the user is created only if the email does not exist yet and storage is wiped on restart anyway).
- **Disable/rollback:** `az containerapp update -n quotes-api -g thinkschool-rg --set-env-vars TestAccount__Enabled=false`, and optionally
  `az containerapp secret remove ... --secret-names test-account-password`. Previous image `day17-3` has no such feature.
- **Ephemeral storage still applies:** SQLite is still in `/tmp`. After any restart/new revision/scale-to-zero the account is recreated, but all
  quotes created by it are gone. Two test quotes now exist in production for the same reason ("Day17 Test", "UI Tester") and will disappear.
- Azure SQL was **not** provisioned and no data was migrated.
