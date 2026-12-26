# Day 17 Piece 1: Angular 21 on Azure Static Web Apps with a Managed Identity BFF

## Objective
Run the Angular Quotes UI on Azure Static Web Apps (HTTPS), talking to the real Week-1 Quotes API
through a Backend-for-Frontend (BFF) that authenticates to the API with a Managed Identity (no client secret).

## Live URLs
| Part | URL |
|---|---|
| Frontend (SWA, Free) | https://wonderful-meadow-0419ae200.4.azurestaticapps.net |
| BFF (Container App `quotes-bff`) | https://quotes-bff.gentleground-64c313f1.centralindia.azurecontainerapps.io |
| Week-1 API (`quotes-api`) | https://quotes-api.gentleground-64c313f1.centralindia.azurecontainerapps.io |
| Custom domain | **Not configured** (no domain owned, no DNS zone available; see deployment.md) |

## Manual Verification Evidence
- [Day17_Quotes_Evidence.pdf](evidence/Day17_Quotes_Evidence.pdf): 6-page PDF of manually collected
  screenshots 01-11 (Azure resources, Static Web App creation, the HTTP 404 trace, the `Quotes.Read`
  app role, the refresh control and loading state, and the live signed-in quote creation).

## Status against the assessment
| Requirement | Status | Evidence |
|---|---|---|
| Live public HTTPS frontend | Done | verification-log.md |
| Real Week-1 API | Done | BFF list/detail return real API responses |
| Managed Identity to the API, no stored client secret | Done | managed-identity.md (API log shows `azp`, `oid`, `roles=Quotes.Read`) |
| CI/CD | Build/test green on GitHub (PR #66). Merged as `068296a`; the first OIDC production deploy succeeded after fixing a subject mismatch (`AADSTS700213`) and re-running; resource-scoped identity, no secrets | deployment.md, verification-log.md |
| Custom domain | **Not done.** No owned or provided domain, no DNS zone, nothing purchased. The live URL is the default `*.azurestaticapps.net` host | deployment.md |
| Lighthouse >= 95 | Met on the live site: mobile median 100, desktop median 100, A11y/Best Practices/SEO 100 (3 runs each) | lighthouse-results.md |
| Loading/empty/error/auth states | Verified (error state simulated by blocking the BFF) | verification-log.md, evidence/*.png |
| Real agent mistakes recorded | Yes | troubleshooting.md |

## Key source files
- `Quotes.Bff/` (Program.cs, UpstreamForwarder.cs, QuotesApiOptions.cs, Dockerfile) and `Quotes.Bff.Tests/`
- `QuotesApi/Extensions/QuoteEndpointExtensions.cs` (`/api/service/quotes`), `QuotesApi/Authorization/*`,
  `QuotesApi/Quotes.Tests.Integration/ServiceReadAuthorizationTests.cs`
- `Day13/piece1/quotes-ui/src/environments/*`, `src/app/http/api-url.ts`, `src/app/app.{ts,html,css}` (nav refresh button)
- `.github/workflows/day17-azure.yml`

## Who did what
- **Kavin (manual):** created the Azure resources, SWA, Entra app role `Quotes.Read`, the first BFF
  (Program.cs with Managed Identity), and the manual findings listed in agent-brief.md.
- **Agent (Claude Code):** everything else in this folder, the API policy and tests, BFF hardening, Docker/ACR/Container
  App deployment, role assignment, frontend wiring, nav refresh button, CI workflow, Lighthouse and browser checks.

## Known limitations
- The API uses **ephemeral SQLite** (options in deployment.md) (`/tmp/quotes.db`): every new revision or restart empties the data. The live list is empty.
- Live login and quote creation were verified with a provisioned test account (see deployment.md); owner-only deletion was not exercised live.
- Lighthouse is 3 runs per form factor on one laptop; re-measure before relying on it.
- The build now prerenders `/`, `/quotes` and `/login` (`@angular/ssr`, static output); see lighthouse-results.md.
- `browser-a11y.mjs`: 53/53 checks pass after the selector fix (mocked API, local dev server).
- Cold start: fixed by `minReplicas: 1` on both apps (was 20-45 s with scale to zero); see performance.md.

## What I should understand for an interview
- Why a BFF: the browser never sees the Managed Identity token, and the SWA Free plan cannot attach Managed Identity to the browser.
- Azure RBAC (AcrPull on the registry) is different from an Entra **app role assignment** (Quotes.Read on the API).
- Why `Quotes.Read` is a separate policy and claim: reuse of `Quotes.Write` would give readers edit access.
- Anonymous 200 is not proof of Managed Identity: the proof is the server-side validated claims.

## Known limitations after merge
- **SQLite is ephemeral** (`/tmp` in the API container): any restart, new revision or scale-to-zero empties users and quotes. Azure SQL is not provisioned.
- **Test account:** `TestAccount__Enabled=true` is still set on the production API for verification. Its password is only a Container App secret. Disable or rotate it when testing ends (deployment.md).
- **Backend deploy is manual:** the CI deployment identity has no role on `quotes-api`.
- **Two different identities:** the runtime Managed Identity (`quotes-bff`) calls the API; the CI OIDC identity (`id-gh-quotes-deploy`) only deploys. See deployment.md.
