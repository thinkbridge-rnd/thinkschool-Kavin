# Piece 1 - Microsoft Entra ID

> **Superseded authorization (Day 3 piece 2).** The `QuotesWrite` authorization policy described in this document was replaced in piece 2 by two named policies: `can-edit-quotes` (claim-based, `permission: quotes.edit`) and `can-delete-own-quote` (custom requirement with a resource-based handler: only the creator of a quote may delete it). The Entra rules for which tokens may write (`Quotes.Write` scope for delegated tokens, `Quotes.Write` role for app-only tokens) are unchanged, and all authentication checks below still apply. This document is kept as the record of the piece 1 implementation and its verification evidence; where it says `QuotesWrite`, read it as the piece 1 state. Current authorization: [../piece2/README.md](../piece2/README.md).

**Goal:** the Quotes API accepts access tokens issued by **Microsoft Entra ID** (formerly Azure AD), while the API's own login (the internal JWT from Day 2) keeps working unchanged.

- Extended the existing `QuotesApi`; no second API was created. `Program.cs` is unchanged.
- `POST /api/quotes` and `DELETE /api/quotes/{id}` accept **either** an internal token **or** an Entra ID v2 access token that carries the `Quotes.Write` permission **and** was issued to an approved client app.
- An `AddPolicyScheme` "selector" looks at the token's issuer and hands the request to the right validator.
- Entra support is switched by `EntraId:Enabled`. When it is `false` (the committed default) the API behaves exactly like Day 2.
- All automated tests run offline; no test contacts Azure.
- Real Entra-issued tokens were used successfully against the API, both before and after the review hardening (`201 Created`); see [section 11](#11-verification-results).

Contents:

1. [Before: the Day 2 architecture](#1-before-the-day-2-architecture)
2. [What changed](#2-what-changed)
3. [Review hardening (Copilot findings)](#3-review-hardening-copilot-findings)
4. [How a request is authenticated now](#4-how-a-request-is-authenticated-now)
5. [What is validated](#5-what-is-validated)
6. [Authentication vs authorization; scopes vs roles](#6-authentication-vs-authorization-scopes-vs-roles)
7. [Configuration](#7-configuration)
8. [Security considerations](#8-security-considerations)
9. [Tests](#tests)
10. [Azure Portal setup (step by step)](#10-azure-portal-setup-step-by-step)
11. [Verification results](#11-verification-results)
12. [Verify with a real Entra token and curl.exe](#12-verify-with-a-real-entra-token-and-curlexe)
13. [Limitations](#13-limitations)
14. [Explaining it to a mentor](#14-explaining-it-to-a-mentor)

---

## 1. Before: the Day 2 architecture

```
Client ──POST /api/auth/login (email + password)──►  API checks the BCrypt hash
       ◄── access_token (HS256 JWT, 15 min) + refresh_token ──
Client ──POST /api/quotes   Authorization: Bearer <access_token>──►
        JwtBearer scheme "Bearer": signature (HMAC key), iss, aud, exp  ──►  RequireAuthorization()  ──►  endpoint
```

- **One issuer:** the API itself. It signs tokens with a secret symmetric key (`Jwt:SigningKey`, kept in User Secrets) and validates them with the same key.
- **One scheme:** `"Bearer"`, configured in `QuotesApi/Extensions/AuthenticationExtensions.cs`.
- **Time:** lifetimes are checked with `IClock` (`JwtLifetimeValidator`), so tests can move a fake clock instead of waiting.
- **Refresh tokens:** rotation and reuse detection (Day 2, piece 2). Not affected by this piece.

## 2. What changed

| File | Change | Why |
| --- | --- | --- |
| `QuotesApi/Services/EntraIdOptions.cs` (new) | The `EntraId` settings: `Enabled`, `Instance`, `TenantId`, `ClientId`, `Audience`, `AllowedClientIds`, `RequiredScope`, `RequiredAppRole`, `ClockSkewSeconds`. Computes the v2 `Authority`/`Issuer`. | One typed place for the Entra settings, validated at startup. |
| `QuotesApi/Extensions/EntraIdAuthenticationExtensions.cs` (new) | Startup validation of `EntraId` (only when enabled) and the `"EntraId"` JwtBearer scheme: validation parameters plus extra checks (`tid`, `ver`, `azp` allow-list, at least one permission). | Keeps Entra-specific code out of the Day 2 file. |
| `QuotesApi/Extensions/AuthenticationExtensions.cs` | Registers three schemes: `"Bearer"` (unchanged validation rules), `"EntraId"`, and the policy scheme `"InternalOrEntraId"` as the default. Adds the `QuotesWrite` policy. Applies `AuthenticationErrors:IncludeDetails` to both schemes. | `AddPolicyScheme` picks between two handlers per request. |
| `QuotesApi/Services/UnvalidatedJwtReader.cs` (new) | Reads `iss` from the bearer token **without** trusting it, and never throws. | Used only for routing; see [section 8](#8-security-considerations). |
| `QuotesApi/Services/AuthenticationErrorOptions.cs` (new) | `AuthenticationErrors:IncludeDetails`; default: details only in Development. | Production responses do not reveal which check failed. |
| `QuotesApi/Authorization/QuotesWriteRequirement.cs` (new) | The `QuotesWrite` policy handler: internal token → allowed; Entra token → needs scope *or* app role, chosen by token type. | Day 2 users keep their access; Entra callers need an explicit permission. |
| `QuotesApi/Extensions/QuoteEndpointExtensions.cs` | `.RequireAuthorization()` → `.RequireAuthorization(AuthorizationPolicies.QuotesWrite)` on POST and DELETE. | Applies the permission check. GET stays public. |
| `QuotesApi/appsettings.json` | `EntraId` section with `Enabled: false`, empty tenant, client and allowed-client IDs, and non-secret defaults. | Day 2 behaviour by default; your tenant's IDs live in User Secrets. |
| `QuotesApi/QuotesApi.Tests/QuotesApiFactory.cs` | Turns Entra on with a made-up tenant and allowed client, creates an in-memory RSA key and gives it to the Entra handler as if it came from Entra. Removes User Secrets and unprefixed environment variables from the test host's configuration. | Every test, including the Day 2 ones, runs with both schemes; no test touches the network or depends on the developer's machine. |
| `QuotesApi/QuotesApi.Tests/TestJwt.cs` | `CreateEntra(...)` builds Entra-shaped v2 tokens. | Each test changes exactly one property of an otherwise valid token. |
| `QuotesApi/QuotesApi.Tests/EntraAuthTests.cs`, `UnvalidatedJwtReaderTests.cs`, `ConfigurationIsolationTests.cs` (new) | Entra, routing and isolation tests. | See [Tests](#tests). |
| `QuotesApi/README.md` | Link to this document; the error-details limitation now says details are Development-only. | |

**Commits on `day3`:**

| Commit | Content |
| --- | --- |
| `6a6d3c6` | Fixed the outdated Day 2 test `CollectionApiTests.MalformedRequests_InDevelopment_ReturnBadRequest`. Since Day 2, `POST /api/quotes` requires a token, so the anonymous malformed request stopped at `401` before the body was read. The test now sends a valid internal JWT. No authentication or validation rule was changed. |
| `5f35978` | Entra ID authentication. **The real-token verification in [section 11](#11-verification-results) was done on this version.** |
| the hardening commit (see `git log`) | Review hardening, [section 3](#3-review-hardening-copilot-findings). |

**No new NuGet package.** The existing `Microsoft.AspNetCore.Authentication.JwtBearer` can point at Entra's authority, discover its signing keys and validate RS256 tokens. `Microsoft.Identity.Web` would also work, but it hides the validation rules this assessment asks us to show.

## 3. Review hardening (Copilot findings)

An independent GitHub Copilot review reported 0 critical, 1 high, 2 medium and 6 low findings. Each was checked against the code and, where possible, against measured behaviour, before anything was changed.

| Finding | Assessment | Resolution |
| --- | --- | --- |
| **H1** Missing real verification evidence | Genuine documentation gap. | [Section 11](#11-verification-results) records the actual real-tenant responses **before hardening** (`201`) and **after hardening** (`201`, `401`, `200`). Checks that were not run are labelled as such; none is presented as done. |
| **M1** Any client app in the tenant could call the API | Security hardening. Before: any client app in the tenant that obtained `Quotes.Write` was accepted. | New required setting `EntraId:AllowedClientIds`. The token's `azp` claim (the client app's ID) must be on the list, otherwise **401**. **Fail closed:** when Entra is enabled, an empty list stops startup. No IDs are hard-coded. |
| **M2** Entra tokens with no permission were authenticated | Hardening; not exploitable before. Such tokens already got `403` on POST/DELETE, and no endpoint used plain `RequireAuthorization()`. A future endpoint could have. | A token with no non-empty `scp` and no non-empty `roles` is rejected by **authentication (401)**. A token with a permission other than `Quotes.Write` still gets **403** from authorization. Internal tokens are unaffected (separate handler). |
| Tests read local User Secrets and environment variables | Genuine test-isolation defect. Measured: an `EntraId__Audience` environment variable reached the Testing host, and the Development-environment test loaded the developer's `secrets.json` (real Entra and seed-user keys). | The test factory removes the `secrets.json` and unprefixed environment-variable configuration sources in every environment. Regression tests assert both. |
| Detailed authentication errors outside Development | Hardening. Measured: in Production, `WWW-Authenticate` named the failed check (for example the audience). | `AuthenticationErrors:IncludeDetails` (default: Development only) for both schemes. Outside Development the 401 still carries `error="invalid_token"` (RFC 6750) but no `error_description`. |
| Metadata/JWKS outage | Behaviour was already safe. Measured: Entra token `401` (not `500`), public GET `200`, internal token `201`. | Regression test added. |
| Multiple `Authorization` headers | Behaviour was already safe. Measured: two valid headers → `401`. | Integration tests added (repeated headers, mixed internal/Entra, comma-joined values). |

## 4. How a request is authenticated now

```
Authorization: Bearer <jwt>
        │
        ▼
Policy scheme "InternalOrEntraId"  (default scheme; validates nothing itself)
  reads "iss" WITHOUT trusting it, only to choose a handler
        │
        ├── EntraId:Enabled = true AND iss == "https://login.microsoftonline.com/{TenantId}/v2.0"
        │        ──► "EntraId" JwtBearer handler                                   any failure → 401
        │              signature RS256 with Entra's published keys · issuer · audience · lifetime
        │              · tid = TenantId · ver = 2.0
        │              · azp ∈ AllowedClientIds            (approved client app)
        │              · non-empty scp or roles            (carries some permission)
        │
        └── everything else: internal tokens, unknown issuers, no token, garbage
                 ──► "Bearer" JwtBearer handler (the Day 2 rules, unchanged)          any failure → 401
        │
        ▼
Endpoint policy "QuotesWrite"                                                       not allowed → 403
  identity from "Bearer"  → allowed (Day 2 behaviour)
  identity from "EntraId" → delegated token (has scp): scp must contain Quotes.Write
                            app-only token (no scp):   roles must contain Quotes.Write
```

Step by step, for an Entra token:

1. **Authentication middleware** calls the default scheme, `InternalOrEntraId`.
2. Its `ForwardDefaultSelector` (`AuthenticationExtensions.SelectScheme`) reads the `Authorization` header, decodes the token's payload without checking anything, and compares `iss` to the configured issuer with an exact, case-sensitive match.
3. The match sends the request to the **`EntraId` handler**. The first time, it downloads `https://login.microsoftonline.com/{TenantId}/v2.0/.well-known/openid-configuration` and the signing keys (JWKS) listed there. It caches them and re-downloads when Entra rotates keys.
4. The handler validates the token ([section 5](#5-what-is-validated)), then runs the extra checks in `OnTokenValidated`. If everything passes, it creates a user (`ClaimsPrincipal`) whose `AuthenticationType` is `"EntraId"`.
5. **Authorization middleware** evaluates `QuotesWrite` ([section 6](#6-authentication-vs-authorization-scopes-vs-roles)).
6. The policy scheme forwards **challenge** (401) and **forbid** (403) too, so a rejected Entra token gets the Entra handler's `WWW-Authenticate: Bearer error="invalid_token"` (plus `error_description` in Development).

## 5. What is validated

| Check | Internal token (`Bearer`, Day 2) | Entra token (`EntraId`) |
| --- | --- | --- |
| Signature | HMAC with `Jwt:SigningKey` | RSA, Entra's public keys from its JWKS endpoint |
| Algorithm | `HS256` only | `RS256` only |
| Unsigned (`alg: none`) | rejected | rejected |
| Issuer (`iss`) | exactly `Jwt:Issuer` | exactly `https://login.microsoftonline.com/{TenantId}/v2.0` |
| Audience (`aud`) | exactly `Jwt:Audience` | exactly `EntraId:Audience` (defaults to the API's client ID), with no trailing-slash leniency |
| Expiry (`exp`) | required, no clock skew | required, 120 s skew (Entra's clock is not ours) |
| Not before (`nbf`) | checked | checked |
| Clock | `IClock` | `IClock` |
| Tenant (`tid`) | – | must equal `TenantId` |
| Version (`ver`) | – | must be `2.0` |
| Client app (`azp`) | – | must be in `EntraId:AllowedClientIds` (compared as GUIDs); missing → rejected |
| Carries a permission | – | non-empty `scp` or `roles`; otherwise rejected |
| Permission for writes | signed in is enough | `scp` contains `Quotes.Write` (delegated) **or** `roles` contains `Quotes.Write` (app-only); otherwise **403** |

Why the audience is the client ID GUID and not `api://...`: a client *requests* the scope as `api://{clientId}/Quotes.Write`, but Entra **v2** access tokens always set `aud` to the API's client ID. The API accepts only that exact value. This also rejects ID tokens (their `aud` is the client app) and tokens for other APIs such as Microsoft Graph.

Why v2 only: by default Entra issues **v1** tokens (`iss = https://sts.windows.net/{tenant}/`, `ver = 1.0`). In the Azure steps we set the API's manifest to request v2 tokens, so one issuer format and one audience format are enough.

Why `azp`: in v2 access tokens `azp` is the client ID of the application that requested the token, for both delegated and app-only tokens. (v1 tokens use `appid`; they are rejected anyway.)

## 6. Authentication vs authorization; scopes vs roles

**Authentication** answers *"is this an acceptable credential, and who is it?"* **Authorization** answers *"may this caller do this particular thing?"*

| Situation | Decided by | Status |
| --- | --- | --- |
| No token, bad signature, wrong issuer/audience/tenant/version, expired | authentication | **401** |
| Token issued to a client app that is not on `AllowedClientIds` | authentication | **401** |
| Token with **no** scope and **no** role at all: it grants nothing in this API | authentication | **401** |
| Valid token with a permission, just not `Quotes.Write` (for example `scp: Quotes.Read`) | authorization (`QuotesWrite`) | **403** |
| Valid token with `Quotes.Write`, or any valid internal token | authorization (`QuotesWrite`) | allowed |

A permissionless token is rejected at authentication rather than authorization, so no identity is ever created for it. A future endpoint that only uses `RequireAuthorization()` therefore cannot be reached with it.

Entra has two kinds of API permission, and they appear in different claims:

| | Delegated permission | Application permission |
| --- | --- | --- |
| Who is calling | an app **on behalf of a signed-in user** | an app **as itself**, no user |
| Defined in Azure as | a **scope** under *Expose an API* | an **app role** (allowed member type: Applications) |
| Granted by | user or admin consent | admin consent only |
| Claim in the token | `scp`: one space-separated string, for example `"openid Quotes.Write"` | `roles`: a JSON array, for example `["Quotes.Write"]` |
| Obtained with | device code (used here), authorization code | client credentials (needs a secret or certificate) |

The rule in `QuotesWriteAuthorizationHandler`:

- **The token has `scp`, so it is delegated.** Only the scopes count. A `roles` claim in a delegated token (a user can be assigned an app role) is ignored, because the scope represents the consent given *to this client app*.
- **The token has no `scp`, so it is app-only.** Only `roles` counts.
- Comparisons are exact and case-sensitive. `Quotes.Write.All`, `quotes.write` or `Quotes.Write,User.Read` do not count as `Quotes.Write`.

This piece uses **device code flow**, a delegated token with `scp`. The app-role path is implemented and tested with in-memory tokens. Getting a real app-only token would need a client secret or certificate, which was deliberately avoided.

## 7. Configuration

`appsettings.json` (committed) contains only non-secret defaults:

```json
"EntraId": {
  "Enabled": false,
  "Instance": "https://login.microsoftonline.com/",
  "TenantId": "",
  "ClientId": "",
  "AllowedClientIds": [],
  "RequiredScope": "Quotes.Write",
  "RequiredAppRole": "Quotes.Write",
  "ClockSkewSeconds": 120
}
```

| Setting | Meaning |
| --- | --- |
| `EntraId:Enabled` | `false`: only internal JWTs; nothing else below is required, and Entra tokens get `401`. `true`: both schemes, and the settings below are validated at startup. |
| `EntraId:Instance` | Entra sign-in host. Must be an absolute `https` URL. |
| `EntraId:TenantId` | Your tenant's ID (GUID). `common`, `organizations` and domain names are rejected because the issuer could not be pinned to one tenant. |
| `EntraId:ClientId` | The **API** app registration's Application (client) ID (GUID). |
| `EntraId:Audience` | Optional; defaults to `ClientId`. The exact `aud` required. |
| `EntraId:AllowedClientIds` | **Required when enabled.** Client IDs (GUIDs) of the app registrations allowed to call the API, matched against `azp`. In User Secrets: `EntraId:AllowedClientIds:0`, `:1`, ...; as environment variables: `EntraId__AllowedClientIds__0`, ... |
| `EntraId:RequiredScope` / `EntraId:RequiredAppRole` | Permission names. |
| `EntraId:ClockSkewSeconds` | 0 to 300. |
| `AuthenticationErrors:IncludeDetails` | `true`/`false`, or unset. Unset means: `error_description` only in Development. Applies to both schemes. |

When `Enabled` is `true` and a setting is wrong, the app **refuses to start** with a message such as `EntraId:AllowedClientIds must list at least one client app ID when EntraId:Enabled is true. Set it with User Secrets (EntraId:AllowedClientIds:0) or the EntraId__AllowedClientIds__0 environment variable.` This is the same `ValidateOnStart` pattern as `Jwt:SigningKey`.

Tenant ID and client IDs are not secrets: Entra puts them in every token. They still go in **User Secrets** (development) or environment variables, so the repository is not tied to one tenant. The Entra side needs **no secret at all**: the API only uses Entra's *public* keys, and the device code client is a public client.

## 8. Security considerations

- **Routing is not validation.** The selector reads `iss` from a token whose signature has not been checked, so an attacker controls it. That is safe because `iss` only decides *which* handler validates the token, and each handler then checks everything.
- **Algorithm confusion is blocked.** Each handler pins its own algorithm (internal `HS256`, Entra `RS256`). Tests prove that an Entra-issuer token signed with the internal HMAC key, or with `RS512`/`PS256`, or unsigned, gets `401`.
- **Approved clients only.** `azp` must be on `AllowedClientIds`, and an empty list stops startup (fail closed). Even if someone consents a different app to `Quotes.Write`, its tokens get `401`.
- **No permissionless identities.** An Entra token without any scope or role never becomes an authenticated user.
- **Least privilege.** Being signed in to the tenant is not enough: the caller needs `Quotes.Write`, granted to an approved client app.
- **One tenant only.** The issuer, the authority and the `tid` claim are all pinned to `TenantId`.
- **Exact audience.** The library's trailing-slash leniency is turned off (`IgnoreTrailingSlashWhenValidatingAudience = false`).
- **Malformed tokens never cause 500s.** `UnvalidatedJwtReader` first calls `CanReadToken` (shape and the 250 KB size limit), then wraps parsing in a `try/catch`. Anything unreadable is routed to the internal handler, which returns `401`.
- **Multiple `Authorization` headers.** JwtBearer joins repeated headers into one value (`Bearer a,Bearer b`), which is not a token; the selector reads the same joined value. Result: `401`, never a mix of two tokens.
- **Minimal error detail outside Development.** A rejected token gets `WWW-Authenticate: Bearer error="invalid_token"` without a description, so an attacker cannot learn which check failed. Development keeps the description for debugging. JwtBearer only describes its own exception types, so the Entra handler also puts the message of its extra checks (tenant, version, client app, permissions) into the description, again only when details are enabled.
- **Metadata outage.** If Entra's metadata or keys cannot be downloaded, Entra tokens get `401` (not `500`); internal tokens and public endpoints keep working.
- **Key rotation is automatic.** JwtBearer re-downloads the JWKS when it sees an unknown `kid` (at most every 5 minutes by default, which limits abuse by random `kid`s).
- **No secrets in Git.** Tokens live only in a PowerShell variable and are never printed. The tests generate their RSA key and HMAC key at runtime and never read User Secrets. The device code client has no secret.
- **Day 2 is untouched.** The internal scheme's validation rules are identical. Its only changes: identities are marked `AuthenticationType = "Bearer"`, and `error_description` follows `AuthenticationErrors:IncludeDetails`.

## Tests

All tests are offline. `QuotesApiFactory` replaces the Entra handler's metadata download with a `StaticConfigurationManager` holding an in-memory RSA public key, and `TestJwt.CreateEntra` signs tokens with the matching private key. The factory also removes User Secrets and unprefixed environment variables from the test host, so results do not depend on the developer's machine.

The factory enables Entra by default, so the **104 Day 2 integration tests** also run with both schemes active. They prove the internal JWT, refresh-token rotation, reuse detection and `IClock` behaviour still work.

Entra and isolation tests:

| Area | Cases |
| --- | --- |
| Delegated scopes | `Quotes.Write` alone / among others / with extra spaces → `201`. `Quotes.Read`, `quotes.write`, `Quotes.Write.All`, `Quotes`, comma-separated → `403`. Role without the scope in a delegated token → `403`. |
| App roles | `["Quotes.Write"]`, `["Quotes.Read","Quotes.Write"]` → `201`. `["Quotes.Read"]`, `["quotes.write"]` → `403`. |
| No permission at all | No `scp`/`roles`, empty or whitespace `scp`, empty `roles`, `[" "]`, both empty → `401`. Authentication itself fails, so no identity exists even on public endpoints. |
| Client allow-list (`azp`) | Allowed (any GUID case) → `201`. Unlisted GUID, the API's own ID, non-GUID, empty, missing `azp` → `401`. App-only token from an unlisted app → `401`. Several listed apps all work. |
| Endpoints | DELETE enforces the same policy (`403` then `204`). GET stays public. |
| Internal JWT | Login, create and delete still work with Entra enabled. No token → `401` with `Bearer` challenge. |
| Audience | `api://{clientId}`, trailing slash, upper-case GUID, Graph, internal audience → `401`. |
| Issuer | Other tenant, v1 `sts.windows.net`, trailing slash, different case, `common` → `401` from the internal handler. |
| Tenant / version | Wrong or missing `tid`, `ver` `1.0` or missing → `401`. |
| Signature / algorithm | Unknown key, impostor key with the trusted `kid`, HS256 with the internal key, RS512, PS256, unsigned → `401`. |
| Lifetime | Expired 60 s ago (inside skew) → `201`. Expired 121 s ago → `401`. Clock advanced past `exp` + skew → `401`. `nbf` 121 s ahead → `401`. No `exp` → `401`. |
| Malformed input | 16 malformed `Authorization` headers → `401`, never `500`. `UnvalidatedJwtReader` unit tests: header parsing, issuer reading, 15 unreadable inputs return `false` without throwing. |
| Multiple headers | Two internal, two Entra, internal + Entra in both orders, Entra + garbage, and one header with two comma-joined bearer values → `401`, nothing saved. |
| Metadata outage | A real network-backed configuration manager whose HTTP calls fail: Entra token `401` (retrieval was attempted), public GET `200`, internal token `201`. |
| Error details | Testing and Production by default: `error="invalid_token"` without `error_description`, for both handlers. Development by default: description present. Non-boolean setting stops startup. |
| `Enabled = false` | Starts with empty tenant, client and allowed-client IDs; internal token → `201`; a valid Entra token → `401`. |
| Startup validation | Bad tenant, client ID, instance, scope, role or skew; empty `AllowedClientIds`; non-GUID or empty allow-list entry → startup fails with the specific message. |
| Configuration isolation | In Testing and Development: no `secrets.json` source and no unprefixed environment-variable source; a planted environment variable is not visible. |

To check that the new tests really detect regressions, each safeguard was disabled once (configuration isolation, allow-list, permission-presence check, internal error details). The related tests failed every time, and the code was restored.

Run from the repository root:

```powershell
dotnet build .\QuotesApi.slnx -c Release
dotnet test .\QuotesApi.slnx -c Release --no-build
```

**Actual results**

| When | Build | Tests |
| --- | --- | --- |
| Before Day 3 (`84f2919`) | succeeded | 148 passed, 1 failed (the outdated test fixed in `6a6d3c6`) |
| After `5f35978` (also independently run by the author: build 8.7 s, 249/249) | succeeded, 0 warnings, 0 errors | 249 passed (45 domain, 204 API) |
| After review hardening (2026-12-09, .NET SDK 10.0.404, Windows 11) | succeeded, 0 warnings, 0 errors | **275 passed**, 0 failed, 0 skipped (45 domain, 230 API) |

```
dotnet build QuotesApi.slnx -c Release
    Build succeeded.
    0 Warning(s)
    0 Error(s)

dotnet test QuotesApi.slnx -c Release --no-build
    Passed!  - Failed: 0, Passed:  45, Skipped: 0, Total:  45 - Tests.Domain.dll (net10.0)
    Passed!  - Failed: 0, Passed: 230, Skipped: 0, Total: 230 - QuotesApi.Tests.dll (net10.0)
```

## 10. Azure Portal setup (step by step)

You will create **two app registrations**:

| Registration | Role | Secret? |
| --- | --- | --- |
| **Quotes API (Day 3)** | The resource. Defines the `Quotes.Write` scope (and app role). Its client ID is the token's audience. | none |
| **Quotes CLI (Day 3)** | The public client you sign in with by device code. It is granted the delegated `Quotes.Write` permission, and its client ID goes in `EntraId:AllowedClientIds`. | none (public client) |

The portal is the **Microsoft Entra admin center**, <https://entra.microsoft.com>. The same pages are in the Azure portal under *Microsoft Entra ID*. Menu names occasionally move; the steps say what to look for.

### Step 0: Get a tenant where you can register apps

You need a tenant in which you may **register applications** and **grant admin consent**.

- **Option A: a work or school tenant** where your account has the *Application Developer* role (to register) and an admin can grant consent.
- **Option B: your own tenant (recommended for learning).** Sign up for a free Azure account at <https://azure.microsoft.com/free> with a Microsoft account. This creates a tenant in which you are Global Administrator.

Then open <https://entra.microsoft.com>, switch to the right directory if you have several, and copy the **Tenant ID** from **Identity → Overview** (`TENANT_ID`).

### Step 1: Register the API

1. **Identity → Applications → App registrations → New registration.**
2. Name `Quotes API (Day 3)`, **single tenant**, no redirect URI → **Register**.
3. Copy the **Application (client) ID** (`API_CLIENT_ID`).

### Step 2: Expose the `Quotes.Write` scope (delegated permission)

1. In *Quotes API (Day 3)* → **Expose an API**.
2. Next to **Application ID URI** click **Add**, accept `api://<API_CLIENT_ID>`, and **Save**.
3. **Add a scope:** name `Quotes.Write`; **Who can consent: Admins only** (recommended); admin consent display name `Create and delete quotes`; description `Allows the app to create and delete quotes in the Quotes API on behalf of the signed-in user.`; state *Enabled* → **Add scope**.

**If you already created the scope with "Admins and users":** open **Expose an API**, click the `Quotes.Write` scope, change **Who can consent** to **Admins only**, and **Save**. Existing grants, including the admin consent from step 6, are not affected. This means a user can no longer consent some other app to `Quotes.Write`. The `AllowedClientIds` check in the API rejects such apps anyway; the two settings back each other up.

### Step 3 (optional): Define the `Quotes.Write` app role (application permission)

In *Quotes API (Day 3)* → **App roles → Create app role**: display name `Quotes writer (application)`, allowed member types **Applications**, value `Quotes.Write`, enabled → **Apply**. Not used for the device code verification. If you ever add an app-only client, its client ID must also be added to `AllowedClientIds`.

### Step 4: Request v2 access tokens

In *Quotes API (Day 3)* → **Manifest**, set `"requestedAccessTokenVersion": 2` inside the `"api"` object (older format: top-level `"accessTokenAcceptedVersion": 2`) → **Save**. Without this, tokens have `iss = https://sts.windows.net/...` and `ver = 1.0`, and the API rejects them.

### Step 5: Register the CLI client (public client, no secret)

1. **App registrations → New registration.** Name `Quotes CLI (Day 3)`, single tenant, no redirect URI → **Register**.
2. Copy its **Application (client) ID** (`CLI_CLIENT_ID`). This is the value for `EntraId:AllowedClientIds`.
3. **Authentication** → **Allow public client flows** → **Yes** → **Save**.
4. Do **not** create a client secret.

### Step 6: Grant the CLI the delegated `Quotes.Write` permission

1. In *Quotes CLI (Day 3)* → **API permissions → Add a permission → APIs my organization uses** → **Quotes API (Day 3)** → **Delegated permissions** → **Quotes.Write** → **Add permissions**.
2. **Grant admin consent for <your tenant>** → **Yes**. The status shows *Granted*.

### Step 7: Choose the user who will sign in

Use your own account, or create a test user (**Identity → Users → New user**) and sign in once at <https://myapps.microsoft.com> to set its password.

### Step 8: Configure the API (User Secrets, outside Git)

From the directory that contains `QuotesApi.csproj`:

```powershell
dotnet user-secrets set "EntraId:Enabled" "true"
dotnet user-secrets set "EntraId:TenantId"            (Read-Host 'Tenant ID')
dotnet user-secrets set "EntraId:ClientId"            (Read-Host 'Quotes API client ID')
dotnet user-secrets set "EntraId:AllowedClientIds:0"  (Read-Host 'Quotes CLI client ID')

# Check that the four EntraId keys exist. Prints values (IDs, plus the Day 2 secrets), so do not share the output.
dotnet user-secrets list
```

The secrets file is `%APPDATA%\Microsoft\UserSecrets\2fa74ea6-cf7f-4c82-a553-9702744b7135\secrets.json`, outside the repository, loaded only in `Development`. To allow a second client later, add `EntraId:AllowedClientIds:1`. To go back to internal-only: `dotnet user-secrets set "EntraId:Enabled" "false"`.

**Upgrading from `5f35978`:** only the `EntraId:AllowedClientIds:0` line is new. Without it the API refuses to start once Entra is enabled.

## 11. Verification results

Only results actually observed are recorded here. Nothing in this section is simulated.

Screenshot of the recorded Entra ID verification results (no tokens or credentials visible):

![Entra ID verification results](evidence/Entra_Verification.jpg)

### Before review hardening (commit `5f35978`)

Performed by the author with a real Microsoft Entra ID tenant, the device code flow and `curl.exe`. **Real Microsoft browser sign-in and access-token retrieval succeeded.** Check A, the actual response:

```
HTTP/1.1 201 Created
Content-Type: application/json; charset=utf-8
Date: Wed, 09 Dec 2026 05:10:54 GMT
Server: Kestrel
Location: /api/quotes/1

{"id":1,"author":"Kavin V","text":"Day 3 Entra ID authentication successful"}
```

| Check | Expected | Actual |
| --- | --- | --- |
| Device code sign-in and token retrieval | access token received | **Succeeded** (reported by the author) |
| Token claims `iss` / `aud` / `ver` / `scp` | v2 issuer / API client ID / `2.0` / contains `Quotes.Write` | not recorded. The API's validation of issuer, audience, version and scope implies these values, but the claims themselves were not captured. |
| A. POST with Entra token | `201 Created` | **`201 Created`** (above) |
| B. POST without token | `401` | not recorded |
| C. POST with tampered token | `401 invalid_token` | not recorded |
| D. DELETE with Entra token | `204 No Content` | not recorded |
| E. Internal login + POST | `201 Created` | not recorded (covered by automated tests) |

### After review hardening (commit `c2a2ef3`: allow-list, permission check, error details)

Performed by the author on 2026-12-09 with the same real Microsoft Entra ID tenant, a new access token from the device code flow, and `curl.exe`, after adding `EntraId:AllowedClientIds:0` (the CLI app's client ID). Actual responses, as reported:

**Test 1: POST with the real Entra access token**

```
HTTP/1.1 201 Created
Date: Wed, 09 Dec 2026 05:41:38 GMT
Location: /api/quotes/2

{"id":2,"author":"Kavin V","text":"Day 3 Entra ID verification after security hardening"}
```

**Test 2: POST without an access token**

```
HTTP/1.1 401 Unauthorized
Date: Wed, 09 Dec 2026 05:42:03 GMT
WWW-Authenticate: Bearer
```

`WWW-Authenticate: Bearer` without `error=` is correct here: RFC 6750 (section 3.1) says no error code should be sent when the request contained no token at all.

**Test 3: public GET endpoint**

```
HTTP/1.1 200 OK
Date: Wed, 09 Dec 2026 05:42:14 GMT
```

Both quotes created so far (id 1 before hardening, id 2 after) were returned.

| Check | Expected | Actual |
| --- | --- | --- |
| Startup with Entra enabled and `EntraId:AllowedClientIds:0` = CLI client ID | starts | **Started.** The API served the requests below. With this version, Entra cannot be enabled with an empty allow-list (startup refuses). |
| A. POST with Entra token from the CLI app | `201 Created` | **`201 Created`** (Test 1). This also shows the token's `azp` matched the allow-list and that it carried `Quotes.Write`; otherwise the hardened API would have answered `401` or `403`. |
| B. POST without token | `401` | **`401 Unauthorized`**, `WWW-Authenticate: Bearer` (Test 2) |
| Public GET `/api/quotes` | `200 OK` | **`200 OK`**, both quotes returned (Test 3) |
| C. POST with tampered token | `401` | not performed in this run (covered by automated tests) |
| D. DELETE with Entra token | `204 No Content` | not performed in this run (covered by automated tests) |
| E. Internal login + POST | `201 Created` | not performed against the real-tenant run. Verified locally after hardening (below) and by automated tests. |
| F. (optional) allow-list rejection with a real token | `401` | not performed (covered by automated tests) |

### Local check after hardening: fail-closed startup and internal JWT (no Entra token)

Run on 2026-12-09 against the Release build, as a separate local process (port 5091, Development, throwaway database). It used a random signing key and seed password generated for the run, the author's User Secrets for tenant and API client IDs, and a placeholder allow-list GUID. **This is not an Entra verification:** no Entra token was involved.

| Check | Expected | Actual |
| --- | --- | --- |
| Start with Entra enabled and no `AllowedClientIds` | startup refused | **Refused:** `EntraId:AllowedClientIds must list at least one client app ID when EntraId:Enabled is true` |
| Start with one allowed client ID | starts | **Started** |
| Internal login (`POST /api/auth/login`) | access token | **Token received** (value not shown) |
| POST with internal token | `201` | **`201`** |
| POST without token | `401` | **`401`** |
| POST with tampered internal token | `401 invalid_token` | **`401`**, `WWW-Authenticate: Bearer error="invalid_token", error_description="The signature key was not found"` |
| DELETE with internal token | `204` | **`204`** |

## 12. Verify with a real Entra token and curl.exe

Windows PowerShell 5.1 assumed. The API and the token commands run in **two** terminals.

### Terminal 1: start the API

From the directory that contains `QuotesApi.csproj`. Stop any running instance first (Ctrl+C), or the build cannot replace `QuotesApi.exe`.

```powershell
dotnet build
$db = Join-Path ([System.IO.Path]::GetTempPath()) "quotes-manual-$([guid]::NewGuid()).db"
$env:ConnectionStrings__DefaultConnection = "Data Source=$db"
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --no-build --no-launch-profile -- --urls http://127.0.0.1:5080
```

If an `EntraId:*` setting is wrong or `AllowedClientIds` is empty, startup stops here with a message naming it.

### Terminal 2: get a delegated token with the device code flow

```powershell
$tenant      = Read-Host 'Tenant ID'
$cliClientId = Read-Host 'Quotes CLI client ID'
$apiClientId = Read-Host 'Quotes API client ID'

# 1. Ask Entra for a device code, for the Quotes.Write scope of the API.
$dc = curl.exe -fsS -X POST "https://login.microsoftonline.com/$tenant/oauth2/v2.0/devicecode" `
    --data-urlencode "client_id=$cliClientId" `
    --data-urlencode "scope=api://$apiClientId/Quotes.Write" | ConvertFrom-Json
$dc.message    # open https://microsoft.com/devicelogin and enter the code shown
```

Sign in in the browser, then:

```powershell
# 2. Poll until sign-in completes. The token is kept in a variable and never printed.
do {
    Start-Sleep -Seconds $dc.interval
    $resp = curl.exe -sS -X POST "https://login.microsoftonline.com/$tenant/oauth2/v2.0/token" `
        --data-urlencode "grant_type=urn:ietf:params:oauth:grant-type:device_code" `
        --data-urlencode "client_id=$cliClientId" `
        --data-urlencode "device_code=$($dc.device_code)" | ConvertFrom-Json
} while ($resp.error -eq 'authorization_pending')

if ($resp.error) { "$($resp.error): $($resp.error_description)" } else { $token = $resp.access_token; 'Token received.' }
```

### Inspect the claims locally (never paste the token into a website or chat)

```powershell
function ConvertFrom-JwtPayload([string]$jwt) {
    $p = $jwt.Split('.')[1].Replace('-', '+').Replace('_', '/')
    switch ($p.Length % 4) { 2 { $p += '==' } 3 { $p += '=' } }
    [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($p)) | ConvertFrom-Json
}
$claims = ConvertFrom-JwtPayload $token
$claims | Select-Object iss, aud, ver, scp, azp
"azp matches the CLI client ID: $($claims.azp -eq $cliClientId)"
```

Expected: `iss` = `https://login.microsoftonline.com/<TENANT_ID>/v2.0`, `aud` = `<API_CLIENT_ID>`, `ver` = `2.0`, `scp` contains `Quotes.Write`, `azp` = `<CLI_CLIENT_ID>`.

### Call the API

```powershell
$base = 'http://127.0.0.1:5080'
$json = @('-H', 'Content-Type: application/json', '--data-binary', '@-')
$auth = @('-H', "Authorization: Bearer $token")

# A. Entra token with Quotes.Write from an allowed client → 201 Created
@{ author = 'Kavin V'; text = 'Day 3 Entra ID authentication after hardening' } |
    ConvertTo-Json -Compress | curl.exe -sS -i @json @auth "$base/api/quotes"

# B. No token → 401
@{ author = 'Nobody'; text = 'No token.' } | ConvertTo-Json -Compress |
    curl.exe -sS -i @json "$base/api/quotes"

# C. Tampered token (one character in the middle of the signature changed) → 401 from the Entra handler.
#    Not the last character: it carries only 2 data bits, so changing it may not change the signature.
$parts = $token.Split('.'); $c = $parts[2][10]
$parts[2] = $parts[2].Remove(10, 1).Insert(10, $(if ($c -eq 'A') { 'B' } else { 'A' }))
$tampered = $parts -join '.'
@{ author = 'Mallory'; text = 'Tampered.' } | ConvertTo-Json -Compress |
    curl.exe -sS -i @json -H "Authorization: Bearer $tampered" "$base/api/quotes"

# D. Delete the quote created in A → 204 (replace 1 with the id returned in A)
curl.exe -sS -i -X DELETE @auth "$base/api/quotes/1"

# E. Internal login still works next to Entra: see QuotesApi/README.md, "Try it with curl.exe".

# Clean up the variables that hold tokens.
Remove-Variable token, tampered, parts, resp, dc, auth, claims
```

**F (optional): prove the allow-list with the real token.** In terminal 1 stop the API, run `dotnet user-secrets set "EntraId:AllowedClientIds:0" "11111111-2222-4333-8444-555555555555"`, and start it again. Repeat A with the same token (get a new one first if you cleaned up): expect `401` with `error_description="The token was issued to a client application that is not allowed."`. Then restore the real CLI client ID with `dotnet user-secrets set "EntraId:AllowedClientIds:0" (Read-Host 'Quotes CLI client ID')` and restart.

A token lasts about 60-90 minutes. After that the API returns `401` with `The token expired at ...`; repeat the device code steps.

**Troubleshooting:**

| Symptom | Likely cause |
| --- | --- |
| Startup: `EntraId:AllowedClientIds must list at least one client app ID` | Step 8, last `user-secrets set` line missing. |
| `AADSTS7000218` / "request body must contain client_assertion or client_secret" | *Allow public client flows* is not enabled on the CLI app (step 5). |
| `AADSTS65001` consent required | Admin consent not granted (step 6). |
| `AADSTS500011` resource principal not found | Wrong `API_CLIENT_ID` in the scope, or the Application ID URI was not saved (step 2). |
| API `401`, `The token was issued to a client application that is not allowed.` | `EntraId:AllowedClientIds:0` is not the CLI's client ID (compare with `$claims.azp`). |
| API `401`, `The token carries no delegated scopes or application roles.` | The token was requested without the `Quotes.Write` scope. |
| API `401`, `The issuer 'https://sts.windows.net/...' is invalid` | Token is v1; set `requestedAccessTokenVersion` to `2` (step 4), then get a new token. |
| API `401`, `The audience ... is invalid` | `EntraId:ClientId` is not the **API** app's client ID. |
| API `401`, `The signature key was not found` for every Entra token | Wrong tenant's keys, or the API cannot reach `login.microsoftonline.com` (metadata outage; see limitations). |
| API `403` | Valid token, but no `Quotes.Write` in `scp`. |
| `401` without `error_description` | The API is not running in Development (by design), or `AuthenticationErrors:IncludeDetails` is `false`. |

## 13. Limitations

- **Single tenant only.** Multi-tenant apps would need issuer validation per tenant plus a tenant allow-list.
- **No Entra user mapping.** Entra callers are not linked to rows in the `Users` table, and they cannot use `/api/auth/refresh` (Entra has its own refresh tokens, which the client manages).
- **Allow-list changes need a restart.** `AllowedClientIds` is read when the Entra handler is first configured; adding a client means changing configuration and restarting.
- **Entra tokens cannot be revoked early** by this API. Like internal access tokens, they stay valid until `exp`. Continuous Access Evaluation is not used.
- **Metadata outage looks like a key problem.** If Entra is unreachable and nothing is cached, Entra tokens get `401` with `The signature key was not found` (Development) rather than a dedicated "identity provider unavailable" response such as `503`. Internal tokens are unaffected.
- **App-only path verified only with in-memory tokens.** A real client-credentials token would need a secret or certificate, which this piece deliberately avoids.
- **Real-tenant checks were partial.** Against the real tenant, POST with a token (`201`), POST without a token (`401`) and public GET (`200`) were verified. Tampered-token, DELETE and allow-list-rejection checks were not run against the real tenant; automated tests cover them ([section 11](#11-verification-results)).
- **Development still shows details.** `error_description` is on in Development, which is where manual runs happen. Never expose a Development instance publicly.

## 14. Explaining it to a mentor

**What did you build?** The Quotes API now trusts two token issuers: itself (Day 2 password login) and Microsoft Entra ID. Writes need either an internal token, or an Entra token with the `Quotes.Write` permission issued to an approved client app.

**Why a policy scheme?** ASP.NET Core runs one default authentication scheme per request. `AddPolicyScheme` creates a scheme that does no validation itself: it forwards to another scheme chosen per request. Ours reads the token's `iss` and forwards Entra tokens to the Entra handler and everything else to the Day 2 handler. Each handler keeps its own rules, so they cannot weaken each other.

**Isn't reading an unvalidated claim dangerous?** Only if you *trust* it. We use it only to choose a validator. Lying about `iss` gets the token sent to a validator that rejects it. The tests include that exact attack (HS256 token claiming to be from Entra).

**How does the API know the signature is Entra's without a secret?** Entra signs with a private RSA key and publishes the public keys at a well-known URL discovered from the authority (`.../v2.0/.well-known/openid-configuration` → `jwks_uri`). JwtBearer downloads and caches them. Public keys can verify but not create signatures.

**What exactly is validated?** Signature (RS256 only), issuer (our tenant's v2 issuer), audience (exactly our API's client ID), lifetime (`exp` required, `nbf`, 2-minute skew, using `IClock`), tenant (`tid`), version (`ver = 2.0`), client app (`azp` on the allow-list), and that the token carries at least one permission. Then authorization checks for `Quotes.Write`.

**Why an allow-list of client apps?** The audience proves a token is *for* our API, but not *which app* asked for it. Without the list, any app in the tenant that obtained `Quotes.Write` could call us. With it, only the CLI we registered can. It fails closed: an empty list stops startup instead of silently allowing everyone.

**Authentication vs authorization: why is a permissionless token 401 but a wrong-permission token 403?** Authentication decides whether the token is an acceptable credential at all; authorization decides what an accepted caller may do. A token with no scope and no role grants nothing in this API, so it is not accepted as a credential (401), and no identity is created that a future endpoint could mistake for "signed in". A token with `Quotes.Read` is a fine credential that lacks *this* permission (403).

**Scopes vs roles?** A scope (`scp`) is a delegated permission: an app acting for a signed-in user. An app role (`roles`) is an application permission: an app acting as itself. If a token has `scp`, we treat it as delegated and only scopes count; otherwise only roles count.

**Why hide error details outside Development?** `error_description` says exactly which check failed ("audience invalid", "signature key not found"), which helps an attacker adjust a forged token. Production keeps only `error="invalid_token"`, which RFC 6750 asks for and which reveals nothing.

**How do you test without Azure, and without your own machine leaking in?** The test factory replaces the Entra handler's metadata download with an in-memory configuration containing a test RSA public key, and the tests sign tokens with the matching private key. It also removes User Secrets and environment variables from the test host, so the same tests give the same results on any machine. Every other validation step is the real production code.

**What happens when Entra is disabled?** `EntraId:Enabled = false` (the default) sends every token to the Day 2 handler, so Entra tokens get `401` and nothing Entra-related is required at startup. When enabled, missing or invalid settings, including an empty allow-list, stop startup with a clear message.
