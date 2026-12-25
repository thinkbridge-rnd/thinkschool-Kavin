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

Data-loss risks: any new revision, restart, scale-to-zero cycle (min replicas 0, cooldown 300 s) or platform move drops `/tmp`,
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
Container Apps Consumption with scale to zero is covered by the monthly free grant for light use (published grant:
180,000 vCPU-seconds, 360,000 GiB-seconds, 2 million requests); SWA Free is $0; the existing ACR Basic and the free-trial credit were
already in use. I did not re-check live pricing during the run, so treat "about $0 incremental" as an estimate.

## CI/CD (`.github/workflows/day17-azure.yml`)
- Runs on push/PR: BFF tests and Angular build + tests (both work without Azure). Actions are pinned to commit SHAs
  (`azure/login` v3.1.1 SHA looked up with the GitHub API).
- `deploy` job: GitHub OIDC (`id-token: write`), no secrets. It is skipped unless repository **variables**
  `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` exist.
- **Blocker:** GitHub-to-Azure OAuth organisation approval is pending, and no federated credential exists. Needed manual steps:
  1. Create an Entra app (or user-assigned identity) for deployment with a federated credential for
     `repo:thinkbridge-rnd/thinkschool-Kavin:environment:production`.
  2. Grant it `Contributor` on `thinkschool-rg` and `AcrPush` on the registry (needs an Owner).
  3. Add the three repository variables and a `production` environment.
- GitHub run on commit df12773: build/test jobs passed, `deploy` skipped. The deploy job itself has **never run**, so deployment
  from CI is unproven. The existing `ci.yml` and `day13-angular.yml` were not changed.
- **Can OIDC be set up without the Portal GitHub OAuth integration?** Yes, technically: the signed-in Azure user is Owner on the
  subscription and admin on the repo, so an Entra app and federated credential can be created with `az ad app create` and
  `az ad app federated-credential create`, roles granted with `az role assignment create`, and variables set with `gh variable set`.
  Not done: it creates an identity with Azure role assignments, which needs your approval. Proposed least privilege: AcrPush on the
  registry; Contributor only on `quotes-bff` and `quotes-ui-kavin` (or the resource group if scoped roles do not cover
  `swa deploy` and identity assignment); subject `repo:thinkbridge-rnd/thinkschool-Kavin:environment:production`.
  The deploy job runs only on `main`, so proving it needs a merge, which is yours to approve.
- The BFF test project is not in `QuotesApi.slnx`: `ci.yml` checks that the solution's test projects equal its own list and gates on API
  coverage, so adding it would have changed a working pipeline. The new workflow runs it instead.

## Custom domain
Not configured. `az staticwebapp hostname list` shows no custom hostnames; `Microsoft.Network` is not registered in this subscription
and `az resource list` finds 0 DNS zones, and no domain is owned. `*.azurestaticapps.net` is **not** a custom domain.
When a domain is provided: add a CNAME `www -> wonderful-meadow-0419ae200.4.azurestaticapps.net` at the DNS provider, run
`az staticwebapp hostname set -n quotes-ui-kavin -g thinkschool-rg --hostname www.<domain>` (Azure issues the certificate),
then add `https://www.<domain>` to the BFF CORS origins (`Cors__AllowedOrigins__2` env var).
