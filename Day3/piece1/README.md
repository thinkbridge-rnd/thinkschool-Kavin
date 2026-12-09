# Piece 1 - Microsoft Entra ID

**Goal:** the Quotes API accepts access tokens issued by **Microsoft Entra ID** (formerly Azure AD), while the API's own login (the internal JWT from Day 2) keeps working unchanged.

- Extended the existing `QuotesApi`; no second API was created. `Program.cs` is unchanged.
- `POST /api/quotes` and `DELETE /api/quotes/{id}` accept **either** an internal token **or** an Entra ID v2 access token that carries the `Quotes.Write` permission.
- An `AddPolicyScheme` "selector" looks at the token's issuer and hands the request to the right validator.
- Entra support is switched by `EntraId:Enabled`. When it is `false` (the committed default) the API behaves exactly like Day 2.
- All automated tests run offline; no test contacts Azure.

Contents:

1. [Before: the Day 2 architecture](#1-before-the-day-2-architecture)
2. [What changed](#2-what-changed)
3. [How a request is authenticated now](#3-how-a-request-is-authenticated-now)
4. [What is validated](#4-what-is-validated)
5. [Permissions: delegated scopes vs application roles](#5-permissions-delegated-scopes-vs-application-roles)
6. [Configuration](#6-configuration)
7. [Security considerations](#7-security-considerations)
8. [Tests](#tests)
9. [Azure Portal setup (step by step)](#9-azure-portal-setup-step-by-step)
10. [Verify with a real Entra token and curl.exe](#10-verify-with-a-real-entra-token-and-curlexe)
11. [Verification results](#11-verification-results)
12. [Limitations](#12-limitations)
13. [Explaining it to a mentor](#13-explaining-it-to-a-mentor)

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
| `QuotesApi/Services/EntraIdOptions.cs` (new) | The `EntraId` settings: `Enabled`, `Instance`, `TenantId`, `ClientId`, `Audience`, `RequiredScope`, `RequiredAppRole`, `ClockSkewSeconds`. Computes the v2 `Authority`/`Issuer`. | One typed place for the Entra settings, validated at startup. |
| `QuotesApi/Extensions/EntraIdAuthenticationExtensions.cs` (new) | Startup validation of `EntraId` (only when enabled) and the `"EntraId"` JwtBearer scheme's validation rules. | Keeps Entra-specific code out of the Day 2 file. |
| `QuotesApi/Extensions/AuthenticationExtensions.cs` | Registers three schemes: `"Bearer"` (unchanged rules), `"EntraId"`, and the policy scheme `"InternalOrEntraId"` as the default. Adds the `QuotesWrite` authorization policy. The internal scheme gets `AuthenticationType = "Bearer"`. | `AddPolicyScheme` is how ASP.NET Core picks between two handlers per request. `AuthenticationType` records which handler validated the caller. |
| `QuotesApi/Services/UnvalidatedJwtReader.cs` (new) | Reads `iss` from the bearer token **without** trusting it, and never throws. | Used only for routing; see [section 7](#7-security-considerations). |
| `QuotesApi/Authorization/QuotesWriteRequirement.cs` (new) | The `QuotesWrite` policy handler: internal token → allowed; Entra token → needs scope *or* app role, chosen by token type. | Day 2 users keep their access; Entra callers need an explicit permission. |
| `QuotesApi/Extensions/QuoteEndpointExtensions.cs` | `.RequireAuthorization()` → `.RequireAuthorization(AuthorizationPolicies.QuotesWrite)` on POST and DELETE. | Applies the permission check. GET stays public. |
| `QuotesApi/appsettings.json` | `EntraId` section with `Enabled: false` and non-secret defaults. Tenant and client IDs are empty. | Day 2 behaviour by default; your tenant's IDs live in User Secrets. |
| `QuotesApi/QuotesApi.Tests/QuotesApiFactory.cs` | Turns Entra on with a made-up tenant, creates an in-memory RSA key and gives it to the Entra handler as if it came from Entra. | Every test, including the 104 Day 2 tests, now runs with both schemes active, and none touches the network. |
| `QuotesApi/QuotesApi.Tests/TestJwt.cs` | `CreateEntra(...)` builds Entra-shaped v2 tokens. | Each test changes exactly one property of an otherwise valid token. |
| `QuotesApi/QuotesApi.Tests/EntraAuthTests.cs`, `UnvalidatedJwtReaderTests.cs` (new) | 100 new tests. | See [Tests](#tests). |
| `QuotesApi/README.md` | Link to this document. | |

**Separate commit, before this work:** `6a6d3c6` fixed the outdated test `CollectionApiTests.MalformedRequests_InDevelopment_ReturnBadRequest`. Since Day 2, `POST /api/quotes` requires a token, so the anonymous malformed request stopped at `401` before the body was read. The test now sends a valid internal JWT. No authentication or validation rule was changed.

**No new NuGet package.** The existing `Microsoft.AspNetCore.Authentication.JwtBearer` can point at Entra's authority, discover its signing keys and validate RS256 tokens. `Microsoft.Identity.Web` would also work, but it hides the validation rules this assessment asks us to show.

## 3. How a request is authenticated now

```
Authorization: Bearer <jwt>
        │
        ▼
Policy scheme "InternalOrEntraId"  (default scheme; validates nothing itself)
  reads "iss" WITHOUT trusting it, only to choose a handler
        │
        ├── EntraId:Enabled = true AND iss == "https://login.microsoftonline.com/{TenantId}/v2.0"
        │        ──► "EntraId" JwtBearer handler
        │              signature RS256 with Entra's published keys · issuer · audience
        │              · lifetime · tid · ver = 2.0
        │
        └── everything else: internal tokens, unknown issuers, no token, garbage
                 ──► "Bearer" JwtBearer handler (the Day 2 rules, unchanged)
        │
        ▼
Endpoint policy "QuotesWrite"
  identity from "Bearer"  → allowed (Day 2 behaviour)
  identity from "EntraId" → delegated token: "scp" must contain Quotes.Write
                            app-only token:  "roles" must contain Quotes.Write
                            otherwise 403 Forbidden
```

Step by step, for an Entra token:

1. **Authentication middleware** calls the default scheme, `InternalOrEntraId`.
2. Its `ForwardDefaultSelector` (`AuthenticationExtensions.SelectScheme`) reads the `Authorization` header, decodes the token's payload without checking anything, and compares `iss` to the configured issuer with an exact, case-sensitive match.
3. The match sends the request to the **`EntraId` handler**. The first time, it downloads `https://login.microsoftonline.com/{TenantId}/v2.0/.well-known/openid-configuration` and the signing keys (JWKS) listed there. It caches them and re-downloads when Entra rotates keys.
4. The handler validates the token ([section 4](#4-what-is-validated)) and, if valid, creates a user (`ClaimsPrincipal`) whose `AuthenticationType` is `"EntraId"`.
5. **Authorization middleware** evaluates `QuotesWrite` ([section 5](#5-permissions-delegated-scopes-vs-application-roles)).
6. The policy scheme forwards **challenge** (401) and **forbid** (403) too, so a rejected Entra token gets the Entra handler's `WWW-Authenticate: Bearer error="invalid_token", error_description="..."`.

**401 vs 403:** `401 Unauthorized` means "I could not establish who you are" (missing, invalid or expired token). `403 Forbidden` means "I know who you are, but you lack `Quotes.Write`".

## 4. What is validated

| Check | Internal token (`Bearer`, Day 2) | Entra token (`EntraId`, new) |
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
| Permission | signed in is enough | `scp` contains `Quotes.Write` (delegated) **or** `roles` contains `Quotes.Write` (app-only) |

Why the audience is the client ID GUID and not `api://...`: a client *requests* the scope as `api://{clientId}/Quotes.Write`, but Entra **v2** access tokens always set `aud` to the API's client ID. The API accepts only that exact value. This also rejects ID tokens (their `aud` is the client app) and tokens for other APIs such as Microsoft Graph.

Why v2 only: by default Entra issues **v1** tokens (`iss = https://sts.windows.net/{tenant}/`, `ver = 1.0`). In the Azure steps we set the API's manifest to request v2 tokens, so one issuer format and one audience format are enough.

## 5. Permissions: delegated scopes vs application roles

Entra has two kinds of API permission, and they appear in different claims:

| | Delegated permission | Application permission |
| --- | --- | --- |
| Who is calling | an app **on behalf of a signed-in user** | an app **as itself**, no user |
| Defined in Azure as | a **scope** under *Expose an API* | an **app role** (allowed member type: Applications) |
| Granted by | user or admin consent | admin consent only |
| Claim in the token | `scp`: one space-separated string, for example `"openid Quotes.Write"` | `roles`: a JSON array, for example `["Quotes.Write"]` |
| Obtained with | device code (used here), authorization code | client credentials (needs a secret or certificate) |

The rule in `QuotesWriteAuthorizationHandler`:

- **The token has `scp`, so it is delegated.** Only the scopes count. A `roles` claim in a delegated token (a user can be assigned an app role) is ignored, because the scope represents the consent the user or admin gave *to this client app*.
- **The token has no `scp`, so it is app-only.** Only `roles` counts.
- Comparisons are exact and case-sensitive. `Quotes.Write.All`, `quotes.write` or `Quotes.Write,User.Read` do not count as `Quotes.Write`.

This piece uses **device code flow**, a delegated token with `scp`. The app-role path is implemented and tested with in-memory tokens. Getting a real app-only token would need a client secret or certificate, which was deliberately avoided.

## 6. Configuration

`appsettings.json` (committed) contains only non-secret defaults:

```json
"EntraId": {
  "Enabled": false,
  "Instance": "https://login.microsoftonline.com/",
  "TenantId": "",
  "ClientId": "",
  "RequiredScope": "Quotes.Write",
  "RequiredAppRole": "Quotes.Write",
  "ClockSkewSeconds": 120
}
```

| Setting | Meaning |
| --- | --- |
| `Enabled` | `false`: only internal JWTs; nothing else below is required, and Entra tokens get `401`. `true`: both schemes, and the settings below are validated at startup. |
| `Instance` | Entra sign-in host. Must be an absolute `https` URL. |
| `TenantId` | Your tenant's ID (GUID). `common`, `organizations` and domain names are rejected because the issuer could not be pinned to one tenant. |
| `ClientId` | The **API** app registration's Application (client) ID (GUID). |
| `Audience` | Optional; defaults to `ClientId`. The exact `aud` required. |
| `RequiredScope` / `RequiredAppRole` | Permission names. |
| `ClockSkewSeconds` | 0 to 300. |

When `Enabled` is `true` and a setting is wrong, the app **refuses to start** with a message such as `EntraId:TenantId must be a tenant ID (GUID) when EntraId:Enabled is true. Set it with User Secrets or the EntraId__TenantId environment variable.` This is the same `ValidateOnStart` pattern as `Jwt:SigningKey`.

Tenant ID and client ID are not secrets: Entra puts them in every token. They still go in **User Secrets** (development) or environment variables (`EntraId__TenantId`, two underscores), so the repository is not tied to one tenant. The Entra side needs **no secret at all**: the API only uses Entra's *public* keys, and the device code client is a public client.

## 7. Security considerations

- **Routing is not validation.** The selector reads `iss` from a token whose signature has not been checked, so an attacker controls it. That is safe because `iss` only decides *which* handler validates the token, and each handler then checks everything. A forged token that claims to be from Entra lands in the Entra handler, which accepts only RS256 signatures from Entra's keys.
- **Algorithm confusion is blocked.** A classic attack takes a token for an RSA-validated API and signs it with HMAC, using something the server knows as the "key". Each handler pins its own algorithm (internal `HS256`, Entra `RS256`). Tests prove that an Entra-issuer token signed with the internal HMAC key, or with `RS512`/`PS256`, or unsigned, gets `401`.
- **Malformed tokens never cause 500s.** `UnvalidatedJwtReader` first calls `CanReadToken` (shape and the 250 KB size limit), then wraps parsing in a `try/catch`. Anything unreadable is routed to the internal handler, which returns `401`. Tests send 16 malformed headers (bad Base64, bad JSON, wrong claim types, JWE shape, 300 KB token, empty, `Basic ...`) and assert `401`.
- **One tenant only.** The issuer, the authority and the `tid` claim are all pinned to `TenantId`.
- **Exact audience.** The library's trailing-slash leniency is turned off (`IgnoreTrailingSlashWhenValidatingAudience = false`).
- **Least privilege.** Being signed in to the tenant is not enough. The caller needs `Quotes.Write`, granted to a specific client app.
- **Key rotation is automatic.** Entra rotates signing keys; JwtBearer re-downloads the JWKS when it sees an unknown `kid` (at most every 5 minutes by default, which limits abuse by random `kid`s).
- **No secrets in Git.** Tokens live only in a PowerShell variable and are never printed. The tests generate their RSA key and HMAC key at runtime. The device code client has no secret.
- **Fail fast.** A wrong `EntraId` configuration stops startup instead of failing on the first request.
- **Day 2 is untouched.** The internal scheme's rules are identical; the only addition is `AuthenticationType = "Bearer"` on the identities it creates.

## Tests

All tests are offline. `QuotesApiFactory` replaces the Entra handler's metadata download with a `StaticConfigurationManager` holding an in-memory RSA public key, and `TestJwt.CreateEntra` signs tokens with the matching private key. A test (`EntraHandler_UsesInMemoryMetadata_SoTestsNeverCallAzure`) asserts that the static manager is in place, and also that the production authority, issuer, audience and algorithm are the real v2 values.

The factory enables Entra by default, so the **104 Day 2 integration tests** also run with both schemes active. They prove the internal JWT, refresh-token rotation, reuse detection and `IClock` behaviour still work.

New tests (100):

| Area | Cases |
| --- | --- |
| Delegated scopes | `Quotes.Write` alone / among others / with extra spaces → `201`. `Quotes.Read`, `quotes.write`, `Quotes.Write.All`, `Quotes`, comma-separated, empty → `403`. Role without scope in a delegated token → `403`. |
| App roles | `["Quotes.Write"]`, `["Quotes.Read","Quotes.Write"]` → `201`. `["Quotes.Read"]`, `["quotes.write"]`, `[]` → `403`. Neither `scp` nor `roles` → `403`. |
| Endpoints | DELETE enforces the same policy (`403` then `204`). GET stays public. |
| Internal JWT | Login, create and delete still work with Entra enabled. No token → `401` with `Bearer` challenge. |
| Audience | `api://{clientId}`, trailing slash, upper-case GUID, Graph, internal audience → `401` ("The audience ..."). |
| Issuer | Other tenant, v1 `sts.windows.net`, trailing slash, different case, `common` → `401` from the internal handler ("The issuer ... is invalid"). |
| Tenant / version | Wrong or missing `tid`, `ver` `1.0` or missing → `401`. |
| Signature / algorithm | Unknown key, impostor key with the trusted `kid`, HS256 with the internal key, RS512, PS256, unsigned → `401`. |
| Lifetime | Expired 60 s ago (inside skew) → `201`. Expired 121 s ago → `401`. Clock advanced past `exp` + skew → `401`. `nbf` 121 s ahead → `401`. No `exp` → `401`. |
| Malformed input | 16 malformed `Authorization` headers → `401`, never `500`. `UnvalidatedJwtReader` unit tests: header parsing, issuer reading, 15 unreadable inputs (including `null`) return `false` without throwing. |
| `Enabled = false` | Starts with empty tenant and client IDs; internal token → `201`; a valid Entra token → `401`. |
| Startup validation | Empty, `common`, `organizations` or domain tenant; empty or non-GUID client ID; `http` or invalid instance; empty scope or role; skew 600 → startup fails with the specific message. |

Run from the repository root:

```powershell
dotnet build .\QuotesApi.slnx -c Release
dotnet test .\QuotesApi.slnx -c Release --no-build
```

**Actual results (2026-12-09, .NET SDK 10.0.404, Windows 11):**

```
dotnet build QuotesApi.slnx -c Release
    Build succeeded.
    0 Warning(s)
    0 Error(s)

dotnet test QuotesApi.slnx -c Release --no-build
    Passed!  - Failed: 0, Passed:  45, Skipped: 0, Total:  45 - Tests.Domain.dll (net10.0)
    Passed!  - Failed: 0, Passed: 204, Skipped: 0, Total: 204 - QuotesApi.Tests.dll (net10.0)
```

249 tests in total: 45 domain, 104 Day 2 integration, 100 new Entra tests. Before Day 3 the suite had 1 failing test (the outdated test fixed in `6a6d3c6`).

## 9. Azure Portal setup (step by step)

You will create **two app registrations**:

| Registration | Role | Secret? |
| --- | --- | --- |
| **Quotes API (Day 3)** | The resource. Defines the `Quotes.Write` scope (and app role). Its client ID is the token's audience. | none |
| **Quotes CLI (Day 3)** | The public client you sign in with by device code. It is granted the delegated `Quotes.Write` permission. | none (public client) |

Using a separate client keeps the roles clear: the API *defines* permissions, and the client *is granted* them. It also matches real life, where many clients call one API.

The portal is the **Microsoft Entra admin center**, <https://entra.microsoft.com>. The same pages are in the Azure portal under *Microsoft Entra ID*. Menu names occasionally move; the steps say what to look for.

### Step 0: Get a tenant where you can register apps

You need a tenant in which you may **register applications** and **grant admin consent**.

- **Option A: a work or school tenant** where your account has the *Application Developer* role (to register) and an admin can grant consent. Ask your administrator.
- **Option B: your own tenant (recommended for learning).** Sign up for a free Azure account at <https://azure.microsoft.com/free> with a Microsoft account. This creates a tenant ("Default Directory") in which you are Global Administrator. A credit card may be requested for identity verification; app registrations themselves are free.

Then:

1. Open <https://entra.microsoft.com> and sign in. If you have several tenants, use the settings (gear) icon → *Directories + subscriptions* to switch to the right one.
2. **Identity → Overview** (or *Home*). Copy the **Tenant ID** (a GUID). This is `TENANT_ID`.
3. Note the **Primary domain**, for example `yourname.onmicrosoft.com`.

### Step 1: Register the API

1. **Identity → Applications → App registrations → New registration.**
2. **Name:** `Quotes API (Day 3)`.
3. **Supported account types:** *Accounts in this organizational directory only (single tenant)*.
4. **Redirect URI:** leave empty.
5. **Register.**
6. On the *Overview* page copy the **Application (client) ID**. This is `API_CLIENT_ID`.

### Step 2: Expose the `Quotes.Write` scope (delegated permission)

1. In *Quotes API (Day 3)* → **Expose an API**.
2. Next to **Application ID URI** click **Add**, accept the suggested `api://<API_CLIENT_ID>`, and **Save**.
3. **Add a scope:**
   - Scope name: `Quotes.Write`
   - Who can consent: *Admins and users*
   - Admin consent display name: `Create and delete quotes`
   - Admin consent description: `Allows the app to create and delete quotes in the Quotes API on behalf of the signed-in user.`
   - User consent display name / description: same text
   - State: *Enabled*
4. **Add scope.** The full scope name shown is `api://<API_CLIENT_ID>/Quotes.Write`.

### Step 3 (optional): Define the `Quotes.Write` app role (application permission)

This is not used for the device code verification, but it makes the Azure side match the code's scope/role distinction.

1. In *Quotes API (Day 3)* → **App roles → Create app role.**
2. Display name `Quotes writer (application)`, Allowed member types **Applications**, Value `Quotes.Write`, description `Apps that create and delete quotes without a signed-in user.`, enabled.
3. **Apply.**

### Step 4: Request v2 access tokens

1. In *Quotes API (Day 3)* → **Manifest**.
2. Find `"requestedAccessTokenVersion"` inside the `"api"` object (it is `null` by default, which means v1) and set it to `2`:

   ```json
   "api": {
       "requestedAccessTokenVersion": 2,
   ```

   If your portal shows the older *AAD Graph* manifest format, the property is the top-level `"accessTokenAcceptedVersion": 2`.
3. **Save.**

Without this step, tokens have `iss = https://sts.windows.net/...` and `ver = 1.0`, and the API rejects them with `401`.

### Step 5: Register the CLI client (public client, no secret)

1. **App registrations → New registration.**
2. Name `Quotes CLI (Day 3)`, *single tenant*, no redirect URI → **Register**.
3. Copy its **Application (client) ID**. This is `CLI_CLIENT_ID`.
4. **Authentication** → **Allow public client flows** (under *Advanced settings* / *Settings*) → **Yes** → **Save**. Device code flow requires this.
5. Do **not** create a client secret.

### Step 6: Grant the CLI the delegated `Quotes.Write` permission

1. In *Quotes CLI (Day 3)* → **API permissions → Add a permission → APIs my organization uses** (or the *My APIs* tab).
2. Select **Quotes API (Day 3)** → **Delegated permissions** → tick **Quotes.Write** → **Add permissions**.
3. Click **Grant admin consent for <your tenant>** → **Yes**. The status column shows a green *Granted*.

You can leave the default `User.Read` (Microsoft Graph) permission; it does not matter here.

### Step 7: Choose the user who will sign in

Either use your own admin account, or create a test user (recommended: it avoids personal Microsoft account quirks):

1. **Identity → Users → All users → New user → Create new user.**
2. User principal name `quotes.tester@<primary domain>`, display name `Quotes Tester`, auto-generate the password and copy it once.
3. **Create.**
4. In a private browser window, sign in once at <https://myapps.microsoft.com> as the new user to set a permanent password (and register MFA if security defaults ask for it).

### Step 8: Configure the API (User Secrets, outside Git)

From the directory that contains `QuotesApi.csproj`:

```powershell
dotnet user-secrets set "EntraId:Enabled" "true"
dotnet user-secrets set "EntraId:TenantId" "<TENANT_ID>"
dotnet user-secrets set "EntraId:ClientId" "<API_CLIENT_ID>"
```

The secrets file is `%APPDATA%\Microsoft\UserSecrets\2fa74ea6-cf7f-4c82-a553-9702744b7135\secrets.json`, outside the repository, loaded only in `Development`. To go back to internal-only: `dotnet user-secrets set "EntraId:Enabled" "false"`.

## 10. Verify with a real Entra token and curl.exe

Windows PowerShell 5.1 assumed. The API and the token commands run in **two** terminals.

### Terminal 1: start the API

From the directory that contains `QuotesApi.csproj` (same as the main README):

```powershell
dotnet build
$db = Join-Path ([System.IO.Path]::GetTempPath()) "quotes-manual-$([guid]::NewGuid()).db"
$env:ConnectionStrings__DefaultConnection = "Data Source=$db"
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --no-build --no-launch-profile -- --urls http://127.0.0.1:5080
```

If an `EntraId:*` setting is wrong, startup stops here with a message naming it.

### Terminal 2: get a delegated token with the device code flow

```powershell
$tenant      = Read-Host 'Tenant ID'
$cliClientId = Read-Host 'Quotes CLI client ID'
$apiClientId = Read-Host 'Quotes API client ID'

# 1. Ask Entra for a device code, for the Quotes.Write scope of the API.
$dc = curl.exe -fsS -X POST "https://login.microsoftonline.com/$tenant/oauth2/v2.0/devicecode" `
    --data-urlencode "client_id=$cliClientId" `
    --data-urlencode "scope=api://$apiClientId/Quotes.Write" | ConvertFrom-Json
$dc.message    # "To sign in, use a web browser to open https://microsoft.com/devicelogin and enter the code ..."
```

Open <https://microsoft.com/devicelogin>, enter the code, and sign in as the user from step 7. Then:

```powershell
# 2. Poll the token endpoint until sign-in completes. The token is kept in a variable and never printed.
do {
    Start-Sleep -Seconds $dc.interval
    $resp = curl.exe -sS -X POST "https://login.microsoftonline.com/$tenant/oauth2/v2.0/token" `
        --data-urlencode "grant_type=urn:ietf:params:oauth:grant-type:device_code" `
        --data-urlencode "client_id=$cliClientId" `
        --data-urlencode "device_code=$($dc.device_code)" | ConvertFrom-Json
} while ($resp.error -eq 'authorization_pending')

if ($resp.error) { "$($resp.error): $($resp.error_description)" } else { $token = $resp.access_token; 'Token received.' }
```

### Inspect the token's claims locally (never paste the token into a website or chat)

```powershell
function ConvertFrom-JwtPayload([string]$jwt) {
    $p = $jwt.Split('.')[1].Replace('-', '+').Replace('_', '/')
    switch ($p.Length % 4) { 2 { $p += '==' } 3 { $p += '=' } }
    [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($p)) | ConvertFrom-Json
}
ConvertFrom-JwtPayload $token | Select-Object iss, aud, ver, scp, roles
```

Expected: `iss` = `https://login.microsoftonline.com/<TENANT_ID>/v2.0`, `aud` = `<API_CLIENT_ID>`, `ver` = `2.0`, `scp` contains `Quotes.Write`. (`tid` should also equal your tenant ID; it is left out above only to keep the output short.)

### Call the API

```powershell
$base = 'http://127.0.0.1:5080'
$json = @('-H', 'Content-Type: application/json', '--data-binary', '@-')
$auth = @('-H', "Authorization: Bearer $token")

# A. Entra token with Quotes.Write → 201 Created
@{ author = 'Grace Hopper'; text = 'The most dangerous phrase is: we have always done it this way.' } |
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

# D. Delete the quote created in A with the Entra token → 204 (replace 1 with the id returned in A)
curl.exe -sS -i -X DELETE @auth "$base/api/quotes/1"

# E. Day 2 internal login still works next to Entra (see the main README, "Try it with curl.exe").

# Clean up the variables that hold tokens.
Remove-Variable token, tampered, parts, resp, dc, auth
```

A token lasts about 60-90 minutes. After that the API returns `401` with `error_description="The token expired at ..."`; repeat the device code steps.

**Troubleshooting:**

| Symptom | Likely cause |
| --- | --- |
| `AADSTS7000218` / "request body must contain client_assertion or client_secret" | *Allow public client flows* is not enabled on the CLI app (step 5). |
| `AADSTS65001` consent required | Admin consent not granted (step 6). |
| `AADSTS500011` resource principal not found | Wrong `API_CLIENT_ID` in the scope, or the Application ID URI was not saved (step 2). |
| API `401`, `The issuer 'https://sts.windows.net/...' is invalid` | Token is v1; set `requestedAccessTokenVersion` to `2` (step 4), then get a new token. |
| API `401`, `The audience ... is invalid` | `EntraId:ClientId` is not the **API** app's client ID. |
| API `401`, `The issuer 'https://login.microsoftonline.com/<other>/v2.0' is invalid` | `EntraId:TenantId` is a different tenant. |
| API `403` | Token has no `Quotes.Write` in `scp` (check step 6 and the requested scope). |
| API `401` and the log mentions the metadata address | The API cannot reach `login.microsoftonline.com` over HTTPS (proxy or firewall). |

## 11. Verification results

**Pending.** Recorded here only after a real Entra-issued token has been obtained and used. Nothing in this section is simulated.

| Check | Expected | Actual |
| --- | --- | --- |
| Token claims `iss` / `aud` / `ver` / `scp` | v2 issuer for the tenant / API client ID / `2.0` / contains `Quotes.Write` | _pending_ |
| A. POST with Entra token | `201 Created` | _pending_ |
| B. POST without token | `401` | _pending_ |
| C. POST with tampered token | `401 invalid_token` | _pending_ |
| D. DELETE with Entra token | `204 No Content` | _pending_ |
| E. Internal login + POST | `201 Created` | _pending_ |

## 12. Limitations

- **Single tenant only.** Multi-tenant apps would need issuer validation per tenant plus a tenant allow-list.
- **No Entra user mapping.** Entra callers are not linked to rows in the `Users` table, and they cannot use `/api/auth/refresh` (Entra has its own refresh tokens, which the client manages).
- **The client app is not restricted.** Any client app in the tenant that an admin grants `Quotes.Write` can call the API. Checking `azp` against an allow-list would restrict this further.
- **Entra tokens cannot be revoked early** by this API. Like internal access tokens, they stay valid until `exp`. Entra's Continuous Access Evaluation is not used.
- **Metadata needs network access.** The first Entra request downloads metadata and keys; if Entra is unreachable and nothing is cached, Entra tokens get `401`. Internal tokens are unaffected.
- **App-only path verified only with in-memory tokens.** A real client-credentials token would need a secret or certificate, which this piece deliberately avoids.
- **`error_description` is detailed** (JwtBearer's default), as in Day 2. Useful for learning; production could turn it off.

## 13. Explaining it to a mentor

**What did you build?** The Quotes API now trusts two token issuers: itself (Day 2 password login) and Microsoft Entra ID. Writes need either an internal token or an Entra token with the `Quotes.Write` permission.

**Why a policy scheme?** ASP.NET Core runs one default authentication scheme per request. `AddPolicyScheme` creates a scheme that does no validation itself: it forwards to another scheme chosen per request. Ours reads the token's `iss` and forwards Entra tokens to the Entra handler and everything else to the Day 2 handler. Each handler keeps its own rules, so they cannot weaken each other.

**Isn't reading an unvalidated claim dangerous?** Only if you *trust* it. We use it only to choose a validator. Lying about `iss` gets the token sent to a validator that rejects it. The tests include that exact attack (HS256 token claiming to be from Entra).

**How does the API know the signature is Entra's without a secret?** Entra signs with a private RSA key and publishes the public keys at a well-known URL discovered from the authority (`.../v2.0/.well-known/openid-configuration` → `jwks_uri`). JwtBearer downloads and caches them. Public keys can verify but not create signatures, so the API stores no secret for Entra.

**What exactly is validated?** Signature (RS256 only), issuer (our tenant's v2 issuer), audience (exactly our API's client ID), lifetime (`exp` required, `nbf`, 2-minute skew, using `IClock`), tenant (`tid`) and version (`ver = 2.0`). Then the permission.

**Scopes vs roles?** A scope (`scp`) is a delegated permission: an app acting for a signed-in user. An app role (`roles`) is an application permission: an app acting as itself. If a token has `scp`, we treat it as delegated and only scopes count; otherwise only roles count.

**Why two app registrations?** The API registration *defines* permissions and is the token's audience. The CLI registration is the client that *receives* the permission. Because the CLI is a public client using device code, no secret exists anywhere.

**How do you test without Azure?** The test factory replaces the Entra handler's metadata download with an in-memory configuration containing a test RSA public key, and the tests sign tokens with the matching private key. Every other validation step is the real production code.

**What happens when Entra is disabled?** `EntraId:Enabled = false` (the default) sends every token to the Day 2 handler, so Entra tokens get `401` and nothing Entra-related is required at startup. When enabled, missing or invalid settings stop startup with a clear message.
