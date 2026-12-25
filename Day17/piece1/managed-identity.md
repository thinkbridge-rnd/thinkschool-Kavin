# Managed Identity

## Identities
| Name | Kind | Used for |
|---|---|---|
| `id-quotes-api` | user-assigned | `AcrPull` (Azure RBAC) for pulling images. Unchanged purpose. Also attached to `quotes-bff` for image pull only |
| `quotes-bff` | system-assigned | Calling the API: client (app) ID `fd11c41f-7c96-43af-bacd-e871edfcb017`, object ID `0aa2bd07-8a67-4af4-b59d-89a1a6cc06fc` |

IDs are not secrets. Tenant `b80a9686-2861-452d-8a9a-4857f9c6ffa5`, API app `bfa6602e-2f32-49c7-86a8-13f844e30214`,
API service principal `94d80329-70f9-4fe0-8df0-5dcba0090053`, role `Quotes.Read` = `ec0405f3-8d3e-477c-8287-89d4b04607da` (discovered with `az ad sp list`).

## Azure RBAC vs Entra app role
- Azure RBAC (`AcrPull`) controls access to **Azure resources**. It cannot authorise a call to the Quotes API.
- The Entra **app role assignment** (`Quotes.Read`) puts `roles: ["Quotes.Read"]` into tokens the BFF identity gets for
  `api://bfa6602e-.../.default`. It was created with Microsoft Graph:
  `POST /servicePrincipals/{bffPrincipalId}/appRoleAssignments { principalId, resourceId, appRoleId }`, and read back to verify
  (one assignment: `Quotes.Read` on `Quotes API (Day 3)`). `Quotes.Write` was **not** granted. No client secret exists.

## Backend configuration (non-secret env vars)
`EntraId__Enabled=true`, `EntraId__TenantId`, `EntraId__ClientId`, `EntraId__AllowedClientIds__0=<BFF client ID>`.
`RequiredAppRole` was left at `Quotes.Write`; new `ReadAppRole` defaults to `Quotes.Read`. The deployed app previously had no Entra
settings, so there were no existing allowed clients to preserve.

## Proof from the live API (validated claims, no token printed)
API console log on the real BFF call (`GET /api/service/quotes`):

```
Service read accepted: scheme=EntraId aud=bfa6602e-2f32-49c7-86a8-13f844e30214 tid=b80a9686-2861-452d-8a9a-4857f9c6ffa5
azp=fd11c41f-7c96-43af-bacd-e871edfcb017 oid=0aa2bd07-8a67-4af4-b59d-89a1a6cc06fc roles=Quotes.Read
```
- `azp` equals the BFF identity's client ID; `oid` equals its principal ID; `tid` and `aud` match configuration.
- Without a token, `GET /api/service/quotes` returned **401** (live). A token without the role, a delegated user token,
  an internal JWT, a wrong audience/tenant/client and a read-only token trying `POST /api/quotes` are covered by 16 automated
  integration tests (403/401 as appropriate). The live 403 for a read-only token on write was not exercised against Azure
  (the BFF exposes no such call by design).

## Secrets audit
- BFF: no secrets, no env vars, no registry password (verified in `evidence/bff-containerapp-config.json`).
- API: three secret references: `test-account-password` (added Day 17, test login only, see deployment.md), `jwt-signing-key` (signs the API's own internal login JWTs) and
  `appinsights-connection-string` (telemetry). None is an Entra client secret and none is used to call another service.
  The two original ones are required and were not touched.

## Deployment identity (separate)
`id-gh-quotes-deploy` (user-assigned) is used only by GitHub Actions through OIDC. It holds no Quotes API role and cannot call the API; the runtime
identity `quotes-bff` holds no Azure RBAC role except what the platform gives it. Details and rollback: deployment.md.
