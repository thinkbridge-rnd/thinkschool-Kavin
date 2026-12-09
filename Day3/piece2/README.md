# Piece 2 - Authorization policies and claims

**Goal:** protect the Quotes API's write endpoints with two **named authorization policies**: one claim-based, and one built from a custom `IAuthorizationRequirement` and `AuthorizationHandler<T>`. Show `403 Forbidden` when each one fails.

Built on Day 3 piece 1 (internal JWT plus Microsoft Entra ID behind an issuer-based `AddPolicyScheme`). Branch: `day3-authorization-policies`, created from `day3`.

Contents:

1. [Assessment requirements](#1-assessment-requirements)
2. [Authentication vs authorization](#2-authentication-vs-authorization)
3. [Policy 1: `can-edit-quotes` (claim-based)](#3-policy-1-can-edit-quotes-claim-based)
4. [Policy 2: `can-delete-own-quote` (custom requirement and handler)](#4-policy-2-can-delete-own-quote-custom-requirement-and-handler)
5. [Ownership validation](#5-ownership-validation)
6. [Request execution flow](#6-request-execution-flow)
7. [Database migration](#7-database-migration)
8. [What changed](#8-what-changed)
9. [Breaking changes](#9-breaking-changes)
10. [Tests and actual results](#10-tests-and-actual-results)
11. [Actual 403 verification evidence](#11-actual-403-verification-evidence)
12. [What I learned](#12-what-i-learned)
13. [What would break this](#13-what-would-break-this)
14. [Limitations](#14-limitations)
15. [Final review outcome](#15-final-review-outcome)

---

## 1. Assessment requirements

| Requirement | Where |
| --- | --- |
| Two authorization policies | `can-edit-quotes`, `can-delete-own-quote` (`Authorization/AuthorizationPolicies.cs`) |
| One claim-based | `can-edit-quotes`: `RequireClaim("permission", "quotes.edit")` |
| One with a custom `IAuthorizationRequirement` and `AuthorizationHandler<T>` | `CanDeleteOwnQuoteRequirement` and `CanDeleteOwnQuoteHandler : AuthorizationHandler<CanDeleteOwnQuoteRequirement, Quote>` |
| 403 when each policy fails | Automated tests plus a live run: [section 11](#11-actual-403-verification-evidence) |
| Named policies instead of checking roles directly | Endpoints only name policies. No endpoint reads `scp`, `roles` or any other claim. |

## 2. Authentication vs authorization

- **Authentication** answers *"who are you, and is this token acceptable?"* It is done by the two JwtBearer handlers from piece 1 (signature, issuer, audience, lifetime, tenant, version, client allow-list, and so on). Failure: **401 Unauthorized**, with a `WWW-Authenticate: Bearer` challenge.
- **Authorization** answers *"may this authenticated caller do this?"* It is done by the named policies. Failure: **403 Forbidden**, with no `WWW-Authenticate` header, because the token itself is fine.

| Request | Result |
| --- | --- |
| No token, or an invalid token | 401 (authentication) |
| Valid token without `permission: quotes.edit` | 403 (`can-edit-quotes`) |
| Valid token with the permission, deleting someone else's quote | 403 (`can-delete-own-quote`) |
| Valid token with the permission, deleting a missing or already deleted quote | 404 |
| Valid token with the permission, deleting its own quote | 204 |

## 3. Policy 1: `can-edit-quotes` (claim-based)

```csharp
.AddPolicy(AuthorizationPolicies.CanEditQuotes, policy => policy        // "can-edit-quotes"
    .RequireAuthenticatedUser()
    .RequireClaim(QuotesClaimTypes.Permission, QuotesPermissions.Edit)) // "permission" = "quotes.edit"
```

Applied to `POST /api/quotes` and `DELETE /api/quotes/{id}`. It replaces piece 1's `QuotesWrite` custom handler.

**One permission model for both schemes.** The two issuers express permissions differently, so each scheme produces the **same app-level claim**, and the policy only checks that claim:

| Scheme | Where `permission: quotes.edit` comes from |
| --- | --- |
| Internal JWT | `TokenService` writes it into every access token at login and refresh. The token is signed by this API, so the claim is trustworthy. Every internal user may edit quotes, as in Day 2; the token now says so explicitly. |
| Entra ID | `EntraPermissionMapper.ApplyTrustedPermissions`, called at the very end of `OnTokenValidated`, i.e. **only after** every piece 1 check has passed. Delegated token (has `scp`): `scp` split on spaces must contain `Quotes.Write`. App-only token (no `scp`): `roles` must contain `Quotes.Write`. |

**Why normalization is needed.**
1. Entra's `scp` is **one space-separated string** (`"openid Quotes.Write"`). `RequireClaim("scp", "Quotes.Write")` compares the whole value, so it would never match.
2. The rule "delegated tokens use `scp` only, app-only tokens use `roles` only" cannot be expressed with `RequireClaim`. Without it, a role assigned to a user could stand in for the scope the user consented to.

**Supplied permission claims are removed.** Before the mapper adds its own claim, it removes any `permission` claim that came inside the Entra token (Entra can emit custom or optional claims). Only this API decides what `permission` means. A test sends a genuine Entra token with `scp: Quotes.Read` plus `"permission": "quotes.edit"` and gets 403.

**No extra permission granted.** The Entra accept/deny matrix from piece 1 is unchanged: all piece 1 tests for scopes and roles (201/403) still pass with their original expectations.

## 4. Policy 2: `can-delete-own-quote` (custom requirement and handler)

```csharp
public sealed class CanDeleteOwnQuoteRequirement : IAuthorizationRequirement;

public sealed class CanDeleteOwnQuoteHandler : AuthorizationHandler<CanDeleteOwnQuoteRequirement, Quote>
{
    private readonly IQuoteOwnerResolver _owners;                       // injected (DI)

    public CanDeleteOwnQuoteHandler(IQuoteOwnerResolver owners) => _owners = owners;

    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context, CanDeleteOwnQuoteRequirement requirement, Quote quote)
    {
        var ownerId = _owners.GetOwnerId(context.User);                 // from validated claims only
        if (ownerId is not null && quote.IsOwnedBy(ownerId))
            context.Succeed(requirement);
        return Task.CompletedTask;                                      // no Succeed → 403
    }
}
```

```csharp
.AddPolicy(AuthorizationPolicies.CanDeleteOwnQuote, policy => policy    // "can-delete-own-quote"
    .RequireAuthenticatedUser()
    .AddRequirements(new CanDeleteOwnQuoteRequirement()));
```

Registered as singletons: `IQuoteOwnerResolver → QuoteOwnerResolver` and `IAuthorizationHandler → CanDeleteOwnQuoteHandler`. Neither keeps state or depends on scoped services.

**Why resource-based.** Ownership depends on the quote, which only exists once it has been loaded, so the endpoint loads the quote and then evaluates the named policy against it:

```csharp
var quote = await repository.GetByIdAsync(id, ct);
if (quote is null) return Results.NotFound();

var ownership = await authorization.AuthorizeAsync(user, quote, AuthorizationPolicies.CanDeleteOwnQuote);
if (!ownership.Succeeded) return Results.Forbid();   // 403, nothing written

var deleted = await repository.DeleteAsync(id, ct);
```

This is Microsoft's recommended pattern for "owner only" rules. The alternative is a handler that reads the route ID and queries the database itself. It was rejected: it reads the quote twice, couples the handler to `HttpContext`, and cannot return 404 for a missing quote.

## 5. Ownership validation

**The owner is derived only from validated claims.** `CreateQuoteRequest` has no owner field, and extra JSON properties such as `ownerId` are ignored (tested). `QuoteResponse` does not expose the owner.

`QuoteOwnerResolver` builds an **owner key** from the identity that a handler validated. It uses `AuthenticationType` (`"Bearer"` or `"EntraId"`), which each scheme sets, so claims are interpreted only according to the scheme that validated them:

| Identity | Owner key | Rules |
| --- | --- | --- |
| Internal user | `internal:{userId}` | exactly one `sub`, a positive integer (`Users.Id`), written back in canonical form |
| Entra user (delegated) | `entra:{tid}:{oid}` | exactly one `tid` and one `oid`, both non-empty GUIDs, lowercase |
| Entra app-only | `entra:{tid}:{oid}` | `oid` is the client app's service principal |
| Anything else (anonymous, unknown scheme, two identities, missing or malformed claims) | none | the resolver returns `null`: POST → 403, DELETE → 403 |

**No identity collisions.**
- Prefixes separate the schemes: internal user `1` (`internal:1`) and an Entra token whose `sub` is `"1"` can never match. A test does exactly this.
- Entra uses `oid`, not `sub`. `sub` differs for the same user in every client app, while `oid` is stable across the tenant. Directory object IDs are unique, so a user and an app never share a key.
- SQLite `AUTOINCREMENT` never reuses user IDs.

**Entra tokens without `oid`.** It is not assumed that every token has one. `OnTokenValidated` now requires exactly one non-empty GUID `oid`; otherwise **401** (`The token has no valid object ID (oid).` in Development). The resolver also returns `null` for a missing `oid` as a second line of defence.

**Entra app-only identities** (no `scp`, `roles: ["Quotes.Write"]`) may create quotes, and may delete **only quotes they created** (same `oid`). They cannot delete users' quotes, users cannot delete theirs, and other apps cannot either. All of this is tested.

**Legacy quotes** (created before this piece, `OwnerId = NULL`) have no known owner. `Quote.IsOwnedBy` never matches `NULL`, so **nobody can delete them through the API**. They stay readable.

**The domain owns the comparison.** `Quote.Create(author, text, ownerId)` requires an owner (a missing one is a programming error and throws, not a validation error). `Quote.IsOwnedBy` compares exactly and case-sensitively.

## 6. Request execution flow

```
DELETE /api/quotes/7   Authorization: Bearer <token>
  │
  ├─ UseAuthentication
  │    policy scheme "InternalOrEntraId" ─(iss)─► "Bearer" or "EntraId" handler      invalid → 401
  │    Entra only, after all checks: oid required, permission claims normalized
  │
  ├─ UseAuthorization: endpoint metadata .RequireAuthorization("can-edit-quotes")
  │    no user → 401 · no "permission: quotes.edit" claim → 403
  │
  ├─ endpoint
  │    quote = repository.GetByIdAsync(7)                                            null → 404
  │    IAuthorizationService.AuthorizeAsync(user, quote, "can-delete-own-quote")
  │        CanDeleteOwnQuoteHandler: resolver(user) == quote.OwnerId ?                no → 403 (nothing written)
  │    repository.DeleteAsync(7)  (soft delete)                                       gone meanwhile → 404
  │
  └─ 204 No Content
```

`POST /api/quotes` runs the same first two steps. The endpoint then sets `OwnerId` from the resolver; if no owner can be derived, it returns 403.

## 7. Database migration

`Migrations/20261209062953_AddQuoteOwner.cs`:

```csharp
migrationBuilder.AddColumn<string>(name: "OwnerId", table: "Quotes", type: "TEXT", nullable: true);
// Down: DropColumn("OwnerId")
```

- **Non-destructive.** A single nullable `ADD COLUMN` with no default and no data change. Every existing row keeps all its values and gets `OwnerId = NULL`.
- **No backfill.** The real owners were never recorded, so guessing one would hand quotes to the wrong person. `NULL` means "no known owner", which is safe (fail closed).
- Applied automatically at startup (`MigrateAsync` in `Program.cs`, unchanged). Reversible: `Down` drops the column.
- The snapshot's `ProductVersion` annotation changed from 10.0.15 to 10.0.16 because the runtime is newer. This is not a schema change.
- `QuoteOwnerMigrationTests` migrates to the migration before, inserts quotes (active and deleted), a collection, a collection item, a user and a refresh token, migrates to exactly `AddQuoteOwner`, and asserts that every row is unchanged and that `OwnerId` is `NULL`. A second test rolls the migration back.

## 8. What changed

| File | Change |
| --- | --- |
| `Authorization/AuthorizationPolicies.cs` (new) | Policy names, `QuotesClaimTypes`, `QuotesPermissions`, `EntraClaimTypes` |
| `Authorization/EntraPermissionMapper.cs` (new) | Normalizes Entra `scp`/`roles` to `permission: quotes.edit`; removes supplied `permission` claims |
| `Authorization/QuoteOwnerResolver.cs` (new) | `IQuoteOwnerResolver` and implementation: owner keys from validated claims |
| `Authorization/CanDeleteOwnQuoteRequirement.cs` (new) | Custom requirement and resource-based handler |
| `Authorization/QuotesWriteRequirement.cs` (deleted) | Replaced by `can-edit-quotes` plus `EntraPermissionMapper` |
| `Extensions/AuthenticationExtensions.cs` | Registers both policies, the handler and the resolver |
| `Extensions/EntraIdAuthenticationExtensions.cs` | `OnTokenValidated`: requires a GUID `oid`, then calls the mapper; claim names come from `EntraClaimTypes` |
| `Extensions/QuoteEndpointExtensions.cs` | POST: `can-edit-quotes`, owner from the resolver. DELETE: `can-edit-quotes`, then resource-based `can-delete-own-quote` |
| `Services/TokenService.cs` | Internal access tokens carry `permission: quotes.edit` |
| `Models/Quote.cs` | `OwnerId`, `Create(author, text, ownerId)`, `IsOwnedBy` |
| `Migrations/20261209062953_AddQuoteOwner*.cs`, snapshot | Nullable `OwnerId` column |
| Tests | See [section 10](#10-tests-and-actual-results) |

`Program.cs` is unchanged. No NuGet package was added. The piece 1 authentication checks (signature, issuer, audience, lifetime, `tid`, `ver`, client allow-list, permission presence, error-detail setting, configuration isolation) are unchanged; `oid` is an extra check.

## 9. Breaking changes

1. **Internal access tokens issued before this change** have no `permission` claim. They still authenticate, but `POST` and `DELETE` return **403** until the client refreshes (`POST /api/auth/refresh` issues a token with the claim) or logs in again. Access tokens live at most 15 minutes, so this resolves itself.
2. **DELETE is owner-only.** Before, any caller with write permission could delete any quote. A caller who did not create the quote now gets **403**.
3. **Legacy quotes cannot be deleted through the API.** That includes the quotes in an existing development database, such as the two created during the piece 1 Entra verification.
4. **Entra tokens without exactly one GUID `oid`** are rejected with **401**. Real Entra v2 access tokens for users and apps include `oid`.
5. **`Quote.Create` requires an owner.** This is an internal API change; the domain tests and two test seeds were updated.

## 10. Tests and actual results

**Existing tests whose code changed, and why:**

| Test | Change | Reason |
| --- | --- | --- |
| `EntraAuthTests.Delete_RequiresQuotesWritePermissionToo` | The Entra user now creates the quote itself before deleting it. Before, an Entra token deleted a quote created with an internal token (204). | **Intended behaviour change:** DELETE is owner-only. The test still checks that `Quotes.Read` gets 403 and `Quotes.Write` gets 204. |
| `RefreshTokenMigrationTests` | Migrates to exactly `AddRefreshTokens` instead of to the latest migration | It asserted that the last applied migration is `AddRefreshTokens`, so any later migration broke it. The repository's rule is "each migration test migrates to an exact migration name". What it checks is unchanged. |
| `Tests.Domain/QuoteTests`, `ResultTests`, `CollectionApiTests` (seed) | Pass an owner to `Quote.Create` | Signature change only; expected results unchanged |
| `TestJwt.Create` (helper) | Includes `permission: quotes.edit` by default, like `TokenService`; new `subject` and `includeEditPermission` parameters. `CreateEntra` gained `objectId`, `subject` and `extraClaims`. | Day 2 token-validation tests keep testing validation, not permissions |

No other expectation changed.

**New tests (73 = 64 API + 9 domain):**

| File | Cases |
| --- | --- |
| `AuthorizationPolicyTests` (31) | **Policy 1:** no token → 401; login token carries the claim → 201; internal token without the claim → 403 (no `WWW-Authenticate`, nothing saved); claim with another value → 403; Entra scope / space-separated scope / app role → 201, `Quotes.Read`, role in a delegated token, wrong role → 403; `permission` claim smuggled inside an Entra token (string or array) → 403; DELETE without the permission → 403 before lookup. **Policy 2:** internal owner → 204; another internal user (real login) → 403 and row unchanged, then owner → 204; Entra owner (`oid` in another letter case) → 204; another Entra user → 403; internal vs Entra with the same `sub` → 403 both ways; app-only deletes its own → 204, other app / user vs app / app vs user → 403; legacy `NULL` owner → 403 for internal, Entra and app, still readable; missing quote → 404; already deleted → 404 for owner and non-owner; owner without the permission → 403. **Ownership:** `ownerId` in the body ignored; stored keys are prefixed and normalized; response has only `id`, `author`, `text`. **Entra `oid`:** missing, non-GUID, empty GUID, braces format, two values → 401. |
| `AuthorizationUnitTests` (31) | Resolver: internal key, 7 malformed `sub` values, none or two `sub`s, Entra key lowercased, 5 missing or malformed `tid`/`oid`, Entra claims in an internal identity ignored, anonymous / unknown scheme / two identities → null. Mapper: 7 scope/role cases, supplied claims removed, replaced by its own (issuer `QuotesApi`). Handler: owner, non-owner, legacy; a resource that is not a `Quote` is ignored. |
| `QuoteOwnerMigrationTests` (2) | Existing rows unchanged, `OwnerId` NULL; rollback removes the column |
| `Tests.Domain/QuoteTests` (+9) | Owner recorded, exact comparison (4), missing owner throws (3), too long throws |

(Theory cases are counted individually, the way the test runners count them.)

**Mutation check.** To prove the new tests detect regressions, each safeguard was broken once and the 62 authorization tests (`AuthorizationPolicyTests` + `AuthorizationUnitTests`) run; the code was restored after each mutant. Every mutant was caught:

| Mutant | Failing tests |
| --- | --- |
| Supplied `permission` claims are kept | 4 |
| Ownership check always succeeds | 8 |
| Entra identities keyed like internal ones (by `sub`) | 10 |
| `can-edit-quotes` does not require the claim | 9 |
| Empty-GUID `oid` accepted | 1 (the empty-GUID case) |

**Actual results (2026-12-09, .NET SDK 10.0.404, Windows 11), from the repository root:**

```
dotnet build .\QuotesApi.slnx -c Release
    Build succeeded.
    0 Warning(s)
    0 Error(s)

dotnet test .\QuotesApi.slnx -c Release --no-build
    Passed!  - Failed: 0, Passed:  54, Skipped: 0, Total:  54 - Tests.Domain.dll (net10.0)
    Passed!  - Failed: 0, Passed: 294, Skipped: 0, Total: 294 - QuotesApi.Tests.dll (net10.0)
```

348 tests in total (before this piece: 275 = 45 + 230). All tests are offline. They use in-memory RSA keys for Entra and never read User Secrets or environment variables.

**Independent verification (reported by the repository owner, 2026-12-09)** on commit `3309093` with a clean working tree:

| Check | Result |
| --- | --- |
| Release build | Succeeded (6.4 seconds) |
| Tests | 348 total: 348 passed, 0 failed, 0 skipped |

## 11. Actual 403 verification evidence

### Live run (local process)

Run on 2026-12-09 against the Release build: a separate local process (`http://127.0.0.1:5091`, Development, throwaway SQLite database, all migrations applied at startup). It used a random signing key and random passwords generated in memory, and two seeded internal users, Alice and Bob (the server was restarted to seed the second user on the same database). Entra was enabled with a placeholder allow-list. No secret or token was printed or saved; the database and log were deleted afterwards. Responses are copied from the run's output (headers limited to `WWW-Authenticate` and `Location`).

```
Alice logged in; token carries permission = 'quotes.edit' (token not shown)

1. POST /api/quotes as Alice (owner, has quotes.edit)
  HTTP/1.1 201 Created
  Location: /api/quotes/1
  {"id":1,"author":"Alice","text":"Owned by Alice"}

2. POST /api/quotes without a token
  HTTP/1.1 401 Unauthorized
  WWW-Authenticate: Bearer

3. POST /api/quotes with a valid internal token WITHOUT the permission claim (policy can-edit-quotes fails)
  HTTP/1.1 403 Forbidden

Bob logged in (sub differs from Alice: True)

4. DELETE /api/quotes/1 as Bob (authenticated, has quotes.edit, not the owner: policy can-delete-own-quote fails)
  HTTP/1.1 403 Forbidden

5. GET /api/quotes/1 after the rejected delete (unchanged)
  HTTP/1.1 200 OK
  {"id":1,"author":"Alice","text":"Owned by Alice"}

6. DELETE /api/quotes/999 as Bob (missing quote)
  HTTP/1.1 404 Not Found

7. DELETE /api/quotes/1 as Alice (owner)
  HTTP/1.1 204 No Content

8. GET /api/quotes/1 after the owner's delete
  HTTP/1.1 404 Not Found

STATUS SEQUENCE: [201, 401, 403, 403, 200, 404, 204, 404]
```

The token in step 3 was built and signed with the server's key, with the claims of an internal token issued before this piece (`iss`, `aud`, `sub`, `email`, `jti`, `iat`, `nbf`, `exp`) and no `permission`. It authenticates, and only the claim-based policy rejects it.

### Automated tests

Both 403s are also asserted on every test run, for example `CanEdit_InternalTokenWithoutThePermissionClaim_Returns403` (also checks that there is no `WWW-Authenticate` header and nothing is saved) and `NonOwner_AnotherInternalUser_Gets403_AndTheQuoteIsUnchanged` (also checks that the row is unchanged).

### With a real Entra token (optional, not run)

Not performed for this piece. To repeat with the real tenant from piece 1 (see `Day3/piece1/README.md`, section 12): get an Entra token, log in as the internal development user, create a quote with the internal token, then `DELETE` it with the Entra token. Expected: `403 Forbidden`.

## 12. What I learned

- **401 and 403 come from different layers.** Authentication rejects the token (401 with a challenge); authorization rejects the action (403 without one). Mixing them up hides bugs and confuses clients.
- **Claims must mean the same thing before a claim policy can be simple.** Entra's `scp` is a space-separated string and has different rules from `roles`. Normalizing both issuers into one app-level `permission` claim, at one trusted point, made the policy a one-line `RequireClaim`.
- **Only trust claims you control the meaning of.** A genuine token can still contain a claim with a name your app uses; removing it before adding the trusted one closes that gap.
- **Ownership checks belong next to the data.** Resource-based authorization (`IAuthorizationService.AuthorizeAsync(user, quote, policy)`) keeps the rule in a named policy while the endpoint decides the 404/403/204 order.
- **An identity is (issuer, subject), not just subject.** Prefixing owner keys per issuer, and using `oid` rather than the per-app `sub` for Entra, prevents one identity from impersonating another.
- **Migrations must be safe for data you cannot repair.** A nullable column with "no owner" is better than guessing an owner.
- **Tests that pin "the latest migration" break with every new migration.** Migrate to an exact name.

## 13. What would break this

| Change | Effect |
| --- | --- |
| Calling `.RequireAuthorization()` without a policy name on a new write endpoint | Any authenticated identity (even without `quotes.edit`) could use it. Always name the policy. |
| Adding `OwnerId` to `CreateQuoteRequest`, or binding the owner from the route or query | Clients could choose their owner. The owner must come only from `IQuoteOwnerResolver`. |
| Mapping Entra permissions in `OnMessageReceived` or before `OnTokenValidated`'s checks | Permissions would be derived from unvalidated tokens. |
| Removing the "remove supplied `permission` claims" step | A custom claim configured in Entra could grant `quotes.edit`. |
| Keying Entra owners by `sub`, or dropping the `internal:` / `entra:` prefixes | The same person gets different keys per client app; different people could collide across issuers. |
| Turning `MapInboundClaims` back on | `sub`, `scp`, `roles`, `oid` get renamed to long URIs and lookups fail (fails closed: 401/403). |
| Changing `AuthenticationType` in either scheme's validation parameters | The resolver no longer recognizes the scheme: every write returns 403 (fails closed). |
| Backfilling `OwnerId` for legacy quotes with a guess | Quotes would be handed to the wrong people. |
| Reusing user IDs (for example recreating the database while old tokens are still valid) | An old token's `sub` could match a new user's quotes until it expires. |
| Making `Quote.OwnerId` changeable | The check-then-delete sequence assumes the owner never changes. |
| A new migration test that migrates to "latest" and asserts the last migration name | It breaks with the next migration. |

## 14. Limitations

- **Every internal user may edit.** `quotes.edit` is issued to every internal user, as in Day 2. Per-user permissions would need storage and management.
- **No admin override.** Nobody can delete legacy quotes or other users' quotes through the API.
- **Legacy quotes remain undeletable** through the API (by design, section 9).
- **Ownership cannot be transferred**, and there is no "list my quotes" endpoint.
- **Collections still take `ownerId` from the request body** (a known Day 2 limitation, outside this piece).
- **Entra app-only and delegated real-tenant checks were not run for this piece.** They are covered by the automated tests with in-memory Entra tokens.
- **404 vs 403 reveals whether a quote ID exists.** Acceptable here, because quotes are publicly readable through `GET`.

## 15. Final review outcome

- **GitHub Copilot code and security review** of the final implementation (commit `3309093`): **0 Critical, 0 High, 0 Medium findings**.
- **Independent Release build and test run:** 348/348 passed ([section 10](#10-tests-and-actual-results)).
- **Accepted limitations:** the items in [section 14](#14-limitations) are accepted for this assessment. None of them lets a caller edit without `quotes.edit` or delete a quote it did not create. They are either intended behaviour (legacy quotes undeletable, no admin override, every internal user may edit), outside this piece (collections), or verification not performed with a real tenant (covered by offline tests and labelled as such).
- The breaking changes in [section 9](#9-breaking-changes) are accepted as intended.
