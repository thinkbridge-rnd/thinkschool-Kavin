# Piece 3 - Lock down the API end-to-end

**Goal:** every endpoint that changes data is protected by a named authorization policy, both token types (internal JWT and Microsoft Entra ID) work everywhere, refresh-token rotation with reuse detection stays intact, WebApplicationFactory tests prove 401 / 403 / 200 / expired / revoked-chain behaviour, and GitHub Actions runs every test on each push and pull request.

Built on Day 3 piece 1 (Entra ID next to the internal JWT) and piece 2 (`can-edit-quotes`, `can-delete-own-quote`). Branch: `day3-api-lockdown`, created from `day3-authorization-policies` at `c1f7c27`.

Contents:

1. [Assessment requirements](#1-assessment-requirements)
2. [Authentication and authorization architecture](#2-authentication-and-authorization-architecture)
3. [Mutating endpoint security matrix](#3-mutating-endpoint-security-matrix)
4. [Intentional anonymous endpoint exceptions](#4-intentional-anonymous-endpoint-exceptions)
5. [Refresh-token rotation and reuse detection](#5-refresh-token-rotation-and-reuse-detection)
6. [Security findings and fixes](#6-security-findings-and-fixes)
7. [Database migration](#7-database-migration)
8. [What changed](#8-what-changed)
9. [Integration test coverage](#9-integration-test-coverage)
10. [Actual build and test results](#10-actual-build-and-test-results)
11. [Actual HTTP verification](#11-actual-http-verification)
12. [GitHub Actions workflow](#12-github-actions-workflow)
13. [PR and CI evidence](#13-pr-and-ci-evidence)
14. [Known limitations](#14-known-limitations)
15. [What I learned](#15-what-i-learned)
16. [What would break this](#16-what-would-break-this)
17. [Final review corrections](#17-final-review-corrections)

---

## 1. Assessment requirements

| Requirement | Status | Where |
| --- | --- | --- |
| Internal JWT and Entra JWT authentication | Done (pieces 1–2), unchanged | Issuer-based policy scheme `InternalOrEntraId`; [section 2](#2-authentication-and-authorization-architecture) |
| Refresh-token rotation with reuse detection | Done (Day 2), unchanged | `RefreshTokenService`; [section 5](#5-refresh-token-rotation-and-reuse-detection) |
| Authorization policies on every mutating endpoint | **Done in this piece** (collections were unprotected) | [section 3](#3-mutating-endpoint-security-matrix); enforced by `EndpointSecurityTests` |
| WebApplicationFactory tests: anonymous → 401 | Done | [section 9](#9-integration-test-coverage) |
| Wrong policy → 403 | Done | [section 9](#9-integration-test-coverage) |
| Correct policy → 200 | **Done in this piece** (`POST /api/collections/{id}/items`) | [section 9](#9-integration-test-coverage) |
| Expired access token → 401 | Done | [section 9](#9-integration-test-coverage) |
| Revoked refresh-token chain → 401 | Done | [section 9](#9-integration-test-coverage) |
| Pushed to GitHub, CI runs the integration tests | Workflow added: `.github/workflows/ci.yml`. **Push, PR and CI run: pending** | [sections 12–13](#12-github-actions-workflow) |
| PR URL, CI run URL, "this is solid" / "needs eyes" | **Pending** | [section 13](#13-pr-and-ci-evidence) |

## 2. Authentication and authorization architecture

```
Request ── UseAuthentication ──────────────────────────────────────────────────────────────
           policy scheme "InternalOrEntraId" reads the (unvalidated) "iss" claim:
             iss = QuotesApi                      → "Bearer"  (HS256, Day 2 signing key, ClockSkew 0)
             iss = login.microsoftonline.com/{tid}/v2.0 → "EntraId" (RS256, JWKS, ClockSkew 120 s,
                                                     tid, ver 2.0, azp allow-list, a permission,
                                                     exactly one GUID oid)
           Entra only, after every check passed: supplied "permission" claims removed,
           permission=quotes.edit added if scp has Quotes.Write (delegated) or roles has it (app-only)
           invalid / expired token → 401 + WWW-Authenticate: Bearer error="invalid_token"
        ── UseAuthorization (endpoint metadata) ───────────────────────────────────────────
           .RequireAuthorization("can-edit-quotes")
             no user → 401 · no "permission: quotes.edit" claim → 403
        ── endpoint ──────────────────────────────────────────────────────────────────────
           load the resource (missing → 404)
           IAuthorizationService.AuthorizeAsync(user, resource, "<owner policy>")   not owner → 403
           write (only after both checks passed)
```

**Named policies** (`Authorization/AuthorizationPolicies.cs`). Endpoints only name policies; none reads `scp`, `roles` or `sub` itself.

| Policy | Kind | Rule | Used by |
| --- | --- | --- | --- |
| `can-edit-quotes` | Claim-based | authenticated + `permission: quotes.edit` | every quote and collection mutation (endpoint metadata) |
| `can-delete-own-quote` | Custom requirement + `AuthorizationHandler<CanDeleteOwnQuoteRequirement, Quote>` | caller's owner key equals `Quote.OwnerId` | `DELETE /api/quotes/{id}` (resource-based) |
| `can-modify-own-collection` (new) | Custom requirement + `AuthorizationHandler<CanModifyOwnCollectionRequirement, Collection>` | caller's owner key equals `Collection.OwnerId` | add / remove collection items (resource-based) |

Collections reuse `can-edit-quotes` as their permission policy: a collection is a curated list of quotes, so the same permission covers both, and there is no separate permission to issue or map.

**Shared owner resolver.** `IOwnerResolver` (renamed from piece 2's `IQuoteOwnerResolver`; same code) is used for quotes and collections. It builds the owner key only from claims that an authentication handler validated, choosing the rules by the identity's `AuthenticationType` (`Bearer` or `EntraId`):

| Identity | Owner key |
| --- | --- |
| Internal user | `internal:{userId}`: exactly one `sub`, a positive integer |
| Entra user (delegated) or app (app-only) | `entra:{tid}:{oid}`: exactly one GUID `tid` and `oid`, lowercase |
| Anything else (anonymous, unknown scheme, two identities, malformed claims) | none → POST returns 403, owner policies fail |

The prefixes make internal and Entra identities impossible to confuse (an Entra token whose `sub` is `"1"` is never `internal:1`); Entra uses the tenant-wide `oid`, not the per-app `sub`.

**Ownership cannot change between the check and the write.** `Collection.OwnerId` and `Quote.OwnerId` are `private init`: no code path changes them after creation. Collection updates are also guarded by the `Version` concurrency token, so the row that is written is the row that was checked; a concurrent change makes the update fail (409) instead of writing.

## 3. Mutating endpoint security matrix

Every `POST`, `PUT`, `PATCH` and `DELETE` endpoint the app maps (there are no `PUT` or `PATCH` endpoints). `EndpointSecurityTests` reads the running app's endpoint metadata and fails if this table and the code disagree.

| Endpoint | Auth | Policies (in order) | Success | Failures |
| --- | --- | --- | --- | --- |
| `POST /api/quotes` | Bearer or EntraId | `can-edit-quotes`; owner from the token | 201 | 401 · 403 · 400 |
| `DELETE /api/quotes/{id}` | Bearer or EntraId | `can-edit-quotes` → load (404) → `can-delete-own-quote` | 204 | 401 · 403 · 404 · 403 |
| `POST /api/collections` | Bearer or EntraId | `can-edit-quotes`; owner from the token | 201 | 401 · 403 · 400 |
| `POST /api/collections/{id}/items` | Bearer or EntraId | `can-edit-quotes` → load (404) → `can-modify-own-collection` → quote lookup (404) | **200** | 401 · 403 · 404 · 403 · 400 · 409 |
| `DELETE /api/collections/{id}/items/{quoteId}` | Bearer or EntraId | `can-edit-quotes` → load (404) → `can-modify-own-collection` → item check (404) | 204 | 401 · 403 · 404 · 403 |
| `POST /api/auth/login` | **Anonymous** (explicit) | password check | 200 | 400 · 401 |
| `POST /api/auth/refresh` | **Anonymous** (explicit) | refresh-token check | 200 | 400 · 401 |
| `POST /api/auth/logout` | **Anonymous** (explicit) | refresh token in body | 204 | 400 |

Read-only endpoints stay public: `GET /api/quotes`, `GET /api/quotes/{id}`, `GET /api/collections/{id}`. The collection response no longer contains `ownerId`, so owner keys (which would contain Entra tenant and object IDs) are never exposed.

The ownership check runs **before** anything else about the resource is revealed: a non-owner adding a missing quote to someone else's collection gets 403, not 404.

## 4. Intentional anonymous endpoint exceptions

These three endpoints change data but must work without an access token. Requiring one would break the protocol: `/refresh` is called precisely because the access token has expired. Each has its own credential check:

| Endpoint | Why anonymous | Security controls (unchanged since Day 2) |
| --- | --- | --- |
| `POST /api/auth/login` | Its job is to issue the first token | Input checked before any lookup; unknown email spends the same BCrypt time as a wrong password; one identical 401 for every credential failure; password limit counted in UTF-8 bytes (BCrypt's 72-byte limit); each login starts its own refresh-token family |
| `POST /api/auth/refresh` | The refresh token is the credential; an expired access token is the normal reason to call it | Only SHA-256 hashes stored; rotation in one write transaction; reuse of a replaced token revokes the whole family; one identical 401 for unknown, expired, revoked and reused tokens |
| `POST /api/auth/logout` | Possession of the refresh token is the proof | Revokes only that token; always 204 for a well-formed request (repeatable, reveals nothing) |

There is **no registration endpoint**: users are created by the Development-only seeder.

Each of the three is marked `.AllowAnonymous()` explicitly, and `EndpointSecurityTests.AnonymousExceptions_AreExactlyLoginRefreshAndLogout_AndAreExplicit` fails if any other mutating endpoint becomes reachable without a policy.

## 5. Refresh-token rotation and reuse detection

Unchanged from Day 2; audited for this piece.

- **Issue (login):** a random 32-byte refresh token; the database stores only its SHA-256 hash, the user, a new `FamilyId` and the expiry (7 days).
- **Rotate (refresh):** in one SQLite write transaction (the write lock is taken before the token is read): find the token by hash; if it was already **replaced**, this is reuse → revoke every still-active token in its family, commit, log a security event (IDs only) and return 401; if it is expired or revoked → 401; otherwise revoke it, record the replacement hash and issue the next token in the same family.
- **Concurrency:** `RevokedAt` is also an EF Core concurrency token. On a conflict the transaction rolls back, the state is re-read and the check runs again, so two simultaneous refreshes with one token give one success and one reuse detection, never two valid descendants.
- **Logout:** revokes only that refresh token.

**Refresh-chain revocation is not access-token revocation.** Reuse detection and logout revoke refresh tokens. Access tokens already issued are self-contained JWTs and remain valid until they expire (at most 15 minutes; internal clock skew is zero). `RefreshTokenApiTests.Logout_DoesNotRevokeAccessTokensAlreadyIssued` documents this; see [limitations](#14-known-limitations).

## 6. Security findings and fixes

Audit of the `day3-authorization-policies` branch before this piece:

| ID | Severity | Finding | Fix |
| --- | --- | --- | --- |
| H1 | **High** | All three collection mutation endpoints were anonymous: anyone could create collections and add or remove items in **any** collection. | `can-edit-quotes` on all three; `can-modify-own-collection` (resource-based) on add and remove item. |
| H2 | **High** | The collection owner came from the request body (`CreateCollectionRequest.OwnerId`): a caller could create collections in someone else's name. | `OwnerId` removed from the request; the owner comes from `IOwnerResolver` (validated claims). Extra JSON properties such as `ownerId` are ignored (tested). |
| M1 | **Medium** | `Collection.OwnerId` was an integer, so it could not represent Entra identities, and the existing values were untrusted. | Migration to a nullable TEXT owner key; existing values cleared ([section 7](#7-database-migration)). |
| M2 | **Medium** | `GET /api/collections/{id}` is public and returned `ownerId`, which with owner keys would expose Entra tenant and object IDs. | `ownerId` removed from `CollectionResponse`; GET stays public. |
| L1 | Low | No rate limiting on login and refresh. | Not changed; documented ([section 14](#14-known-limitations)). |
| L2 | Low | Access tokens cannot be revoked before expiry. | Not changed; documented. |
| L3 | Low | No HTTPS redirection or HSTS in the app. | Not changed; TLS is expected from the host. Documented. |
| L4 | Low | Refresh does not re-check the user account. | Not changed; there is no disable/delete feature. Documented. |

All piece 1 and piece 2 safeguards are unchanged (signature, issuer, audience, lifetime, `tid`, `ver`, client allow-list, permission presence, `oid`, permission normalization, error details only in Development, configuration isolation).

## 7. Database migration

`Migrations/20261209072326_SecureCollectionOwner.cs`: `Collections.OwnerId` changes from `INTEGER NOT NULL` to `TEXT NULL`.

**Why it is hand-written.** SQLite cannot change a column's type in place, so the table must be rebuilt. EF Core's scaffolded `AlterColumn` defers its rebuild to the **end** of the migration, after any custom SQL; an `UPDATE … SET OwnerId = NULL` placed after it actually ran first, against the old `NOT NULL` column, and the migration failed (`NOT NULL constraint failed: Collections.OwnerId`; found by `CollectionOwnerMigrationTests`). The migration therefore performs the same steps EF Core generates for a rebuild, with the owner chosen explicitly:

```sql
CREATE TABLE "ef_temp_Collections" ("Id" INTEGER NOT NULL CONSTRAINT "PK_Collections" PRIMARY KEY AUTOINCREMENT,
                                    "Name" TEXT NOT NULL, "OwnerId" TEXT NULL, "Version" TEXT NOT NULL);
INSERT INTO "ef_temp_Collections" ("Id", "Name", "OwnerId", "Version")
SELECT "Id", "Name", NULL, "Version" FROM "Collections";       -- old owners are never copied
-- (since the final review, the first block starts with: SELECT COUNT(*) FROM "Collections";
--  DROP TABLE IF EXISTS "ef_temp_Collections"; see "Interrupted migrations" below)
PRAGMA foreign_keys = 0;                                         -- outside the transaction
DROP TABLE "Collections";
ALTER TABLE "ef_temp_Collections" RENAME TO "Collections";
PRAGMA foreign_keys = 1;
```

- **Preserved:** every collection's `Id`, `Name` and `Version` (concurrency token), every `CollectionItems` row, the `CollectionItems → Collections` foreign key with `ON DELETE CASCADE`, the item primary key, all quotes, users and refresh tokens. Foreign key checks are off during the swap, so items are neither cascade-deleted nor re-checked.
- **Irreversible data loss (intended): the old owner values are discarded.** They were supplied by clients and cannot be trusted, so they are not converted to `internal:{n}`. Every existing collection gets `OwnerId = NULL`: it stays readable through `GET` but nobody can modify it through the API (no owner key ever matches `NULL`).
- **Rollback (`Down`):** rebuilds the table back to `OwnerId INTEGER NOT NULL`, but **cannot restore the old values**; every collection gets `0` (no real user has Id 0). Owner keys of collections created after the migration are lost on rollback as well.
- `dotnet ef migrations has-pending-model-changes` reports no drift: the model snapshot and the Designer file are EF-generated.

**Interrupted migrations** (added after the final review, [section 17](#17-final-review-corrections)). The first block (create and copy) and the swap each commit separately, and SQLite transactions are atomic, so an interruption can leave only: nothing changed; a leftover `ef_temp_Collections` next to the untouched original `Collections` (interrupted between the copy and the swap); or a finished rebuild that is not yet recorded. In the second case the original table holds every row and the leftover is a disposable copy, so the next run drops it and starts again. It is dropped only while `Collections` exists: the block first reads `Collections`, and the drop shares a transaction with the copy (which also reads it), so if the original were ever missing the step fails and the leftover, possibly the only copy, is kept. A finished but unrecorded rebuild is simply rebuilt again with the same result.

`CollectionOwnerMigrationTests` (6 tests): rows and schema preserved and owners cleared; foreign key still enforced (`SQLITE_CONSTRAINT_FOREIGNKEY`), cascade still works, `Version` still raises `DbUpdateConcurrencyException`; rollback restores the schema without the old values and can be re-applied; a leftover (stale) temp table is discarded and the original data wins; a temp table without the original is never dropped (the migration fails and the rows survive); re-running after a finished but unrecorded rebuild keeps everything.

## 8. What changed

| File | Change |
| --- | --- |
| `Authorization/OwnerResolver.cs` (renamed from `QuoteOwnerResolver.cs`) | `IOwnerResolver` / `OwnerResolver`, shared by quotes and collections; code unchanged |
| `Authorization/CanModifyOwnCollectionRequirement.cs` (new) | Custom requirement and resource-based handler for collections |
| `Authorization/AuthorizationPolicies.cs` | `CanModifyOwnCollection` constant |
| `Extensions/AuthenticationExtensions.cs` | Registers the new handler and policy |
| `Extensions/CollectionEndpointExtensions.cs` | Policies on all three mutations; owner from the token; ownership check before any write |
| `Models/Collection.cs` | `OwnerId` is a `string?` owner key (`private init`); constructor requires an owner; `IsOwnedBy` |
| `Models/CollectionDtos.cs` | `OwnerId` removed from `CreateCollectionRequest` and `CollectionResponse` |
| `Migrations/20261209072326_SecureCollectionOwner*.cs`, snapshot | Column type change, owners cleared |
| `.github/workflows/ci.yml` (new) | CI |
| `QuotesApi/README.md` | Collection contract, curl sample, limitation, link here |
| Tests | [section 9](#9-integration-test-coverage) |

`Program.cs` is unchanged. No NuGet package was added. Quote endpoints and both authentication schemes are unchanged apart from the resolver's name.

**Breaking changes:** `POST /api/collections` no longer accepts an owner and requires a token with `quotes.edit`; adding and removing items requires being the collection's creator; responses no longer include `ownerId`; existing collections can no longer be modified.

## 9. Integration test coverage

All integration tests use `QuotesApiFactory` (`WebApplicationFactory<Program>`): a temporary SQLite file per factory, a random signing key, `FakeClock`, Entra enabled with a fake tenant and an in-memory RSA key (`StaticConfigurationManager`, no network), and no User Secrets or machine environment variables.

### Assessment requirement → tests

| Requirement | Internal JWT | Entra JWT |
| --- | --- | --- |
| Anonymous → 401 | `CollectionAuthorizationTests.Anonymous_EveryCollectionMutation_Returns401_AndChangesNothing`, `AuthApiTests.CreateQuote_WithoutToken_Returns401WithBearerChallengeAndSavesNothing`, `AuthApiTests.DeleteQuote_WithoutToken_Returns401AndKeepsTheQuote`, `AuthorizationPolicyTests.CanEdit_NoToken_Returns401` | (no token: scheme-independent) |
| Wrong policy → 403 (no permission) | `CollectionAuthorizationTests.WithoutTheEditPermission_EveryCollectionMutation_Returns403_AndChangesNothing` (internal case), `CollectionAuthorizationTests.OwnerWithoutTheEditPermission_Gets403`, `AuthorizationPolicyTests.CanEdit_InternalTokenWithoutThePermissionClaim_Returns403` | `…WithoutTheEditPermission_EveryCollectionMutation…` (delegated `Quotes.Read`, app `Quotes.Read`), `AuthorizationPolicyTests.CanEdit_EntraPermissionsAreNormalizedWithTheSameRulesAsBefore` (403 cases) |
| Wrong policy → 403 (not the owner) | `CollectionAuthorizationTests.NonOwner_AnotherInternalUser_Gets403_AndTheCollectionIsUnchanged`, `AuthorizationPolicyTests.NonOwner_AnotherInternalUser_Gets403_AndTheQuoteIsUnchanged` | `CollectionAuthorizationTests.NonOwner_EntraUsers_Get403_InBothDirections`, `…InternalAndEntraIdentities_NeverMatch_EvenWithTheSameSubject`, `AuthorizationPolicyTests.AppOnlyIdentity_CanDeleteOnlyQuotesItCreated` |
| Correct policy → **200** | `CollectionAuthorizationTests.InternalOwner_CreatesCollection_AddsItemWith200_AndRemovesItWith204` | `CollectionAuthorizationTests.EntraOwner_CreatesCollection_AddsItemWith200_AndRemovesItWith204` (Entra user and Entra app) |
| Expired access token → 401 | `CollectionAuthorizationTests.ExpiredInternalAccessToken_Returns401_AndChangesNothing`, `AuthApiTests.AccessToken_IsAcceptedForFifteenMinutesThenRejectedAsExpired`, `AuthApiTests.AccessToken_AtExactExpiry_IsRejected` (clock skew 0) | `CollectionAuthorizationTests.ExpiredEntraAccessToken_BeyondClockSkew_Returns401`, `EntraAuthTests.EntraToken_ExpiredBeyondClockSkew_IsRejected`, `EntraAuthTests.EntraToken_ExpiredWithinClockSkew_IsAccepted` (120 s skew) |
| Reused refresh token revokes the chain | `RefreshTokenApiTests.Reuse_OfAReplacedToken_RevokesTheEntireFamilyAndPreservesTheChain`, `…Reuse_OfAnExpiredReplacedToken_StillRevokesItsActiveDescendants`, `…ConcurrentRefreshes_WithTheSameToken_OneSucceedsOneDetectsReuseAndNoActiveTokenRemains` | n/a (Entra tokens are refreshed by Entra) |
| Revoked chain → 401 afterwards | `RefreshTokenApiTests.Reuse_ThenTheLatestTokenIsRejected` (latest token → 401, no active token left) | n/a |
| Unauthorized mutations leave the database unchanged | Every 401/403 collection test compares a snapshot of name, owner, `Version` and every item before and after; quote tests compare the row | same tests, Entra cases |
| Legacy collections readable, not modifiable | `CollectionAuthorizationTests.LegacyCollection_IsReadable_ButCannotBeModifiedByAnyone` (internal user, Entra user, Entra app) | same test |
| Request-supplied `ownerId` ignored | `CollectionAuthorizationTests.OwnerIdInTheRequestBody_IsIgnored`, `AuthorizationPolicyTests.OwnerSuppliedInTheRequestBody_IsIgnored` | — |
| Unprotected mutating endpoints detected | `EndpointSecurityTests.EveryMutatingEndpoint_RequiresANamedPolicyThatRequiresAnAuthenticatedUser`, `…AnonymousExceptions_AreExactlyLoginRefreshAndLogout_AndAreExplicit`, `…ResourceBasedPolicies_AreRegistered_AndRequireAnAuthenticatedUser` | — |

### New tests in this piece (40)

| File | Tests |
| --- | --- |
| `CollectionAuthorizationTests` (19) | the collection rows above, plus `MissingCollection_Returns404_ForACallerWithThePermission`, `NonOwner_IsRefusedBeforeTheQuoteIsLookedUp`, `Responses_DoNotExposeTheOwner`, `EntraTokenWithoutOid_Returns401_OnCreate` |
| `EndpointSecurityTests` (3) | endpoint metadata guard (above) |
| `CollectionOwnerMigrationTests` (3) | [section 7](#7-database-migration) |
| `AuthorizationUnitTests` (+5) | `CollectionHandler_SucceedsOnlyForTheOwner` (owner, non-owner, legacy), `CollectionHandler_EntraOwner_MatchesByTenantAndObjectId`, `CollectionHandler_IgnoresResourcesThatAreNotCollections` |
| `CollectionTests` (+10) | owner required (3), owner too long, exact `IsOwnedBy` (5), legacy collection owned by nobody |

(Theory cases are counted individually, as the runners count them.)

### Existing tests changed, and why

| Test | Change | Reason |
| --- | --- | --- |
| `CollectionApiTests` (create, invalid name, helper), `CancellationTests` and `QuoteApiTests` helpers | `new CreateCollectionRequest("Favorite quotes")` without `42`; removed the two `OwnerId` assertions | **Intended contract change:** the request and response have no owner. These clients were already authenticated, so expected status codes are unchanged. |
| `CollectionApiTests.SeedCollectionWithOneFreeSlotAsync` | The seeded collection is owned by the logged-in test user (`QuotesApiFactory.TestUserOwnerIdAsync`, new helper) instead of owner `42` | **Intended behaviour change:** only the owner may add items. The concurrency tests that use it still test concurrency. |
| `CollectionTests`, `Tests.Domain/CollectionTests` | `new Collection(name, "internal:42")` instead of `42` | Constructor type change only; expectations unchanged |
| `DependencyInjectionTests.AddInfrastructure_UsesTheExpectedServiceLifetimes` | Adds `services.AddAuthorizationCore()` to the test container | `AddCollectionItemEndpoint` now depends on `IAuthorizationService`, which the app registers in `AddJwtAuthentication`; the test builds only `AddInfrastructure`. The lifetimes it checks are unchanged. |

No other expectation changed.

**Mutation check.** Each new safeguard was broken once and the 61 tests of `CollectionAuthorizationTests`, `EndpointSecurityTests`, `CollectionOwnerMigrationTests` and `AuthorizationUnitTests` run; the code was restored after each. Every mutant was caught:

| Mutant | Failing tests |
| --- | --- |
| Add-item endpoint loses `.RequireAuthorization(...)` | 5 |
| `.AllowAnonymous()` added to create-collection | 6 |
| Add-item skips the ownership check | 5 |
| Collection handler always succeeds | 9 |
| Migration copies the old owners instead of NULL | 1 |

## 10. Actual build and test results

2026-12-09, .NET SDK 10.0.404, Windows 11, from the repository root, with the same commands the workflow runs:

```
dotnet restore QuotesApi.slnx
dotnet build QuotesApi.slnx --configuration Release --no-restore
    Build succeeded.
    0 Warning(s)
    0 Error(s)

dotnet test QuotesApi.slnx --configuration Release --no-build --logger "trx;LogFilePrefix=test-results" --results-directory TestResults --blame-hang-timeout 5m
    Passed!  - Failed: 0, Passed:  54, Skipped: 0, Total:  54 - Tests.Domain.dll (net10.0)
    Passed!  - Failed: 0, Passed: 334, Skipped: 0, Total: 334 - QuotesApi.Tests.dll (net10.0)
```

**388 tests** in total (before this piece: 348 = 54 + 294). Two TRX files were written.

After the final review corrections ([section 17](#17-final-review-corrections)) the suite was run once more, with the workflow's updated command: **391 tests, all passed** (54 + 337).

**One unexplained hang, recorded honestly.** During development one `dotnet test` run did not finish within 10 minutes (the suite normally takes about 30 seconds) and was stopped. It did not reproduce: afterwards the full API test assembly passed 5 times in a row through the xUnit runner (329/329 each, with long-running-test detection on, none reported) and 3 times through `dotnet test` (once with `--blame-hang-timeout`), plus the final run above with 334/334. The cause is unknown. The workflow therefore uses `--blame-hang-timeout 5m` and `timeout-minutes: 20`, so a hang in CI fails the job and names the test instead of running for hours.

## 11. Actual HTTP verification

Run on 2026-12-09 against the Release build as a separate local process (`http://127.0.0.1:5092`, Development, throwaway SQLite database, all migrations applied at startup), with a random signing key and random passwords generated in memory and two seeded internal users (Alice, then Bob after a restart on the same database). No secret or token was printed or saved; the database and log were deleted afterwards. Responses copied from the run's output (headers limited to `WWW-Authenticate` and `Location`; refresh-token bodies omitted because they contain tokens).

```
1. POST /api/collections without a token
  HTTP/1.1 401 Unauthorized
  WWW-Authenticate: Bearer
Alice logged in; token carries permission = 'quotes.edit' (token not shown)
2. POST /api/collections as Alice, body also sends ownerId 999 (ignored)
  HTTP/1.1 201 Created
  Location: /api/collections/1
  {"id":1,"name":"Alice favourites","items":[]}
3. POST /api/quotes as Alice
  HTTP/1.1 201 Created
  Location: /api/quotes/1
  {"id":1,"author":"Ada","text":"First quote"}
4. POST /api/collections/1/items as Alice (owner, has quotes.edit)
  HTTP/1.1 200 OK
  {"id":1,"name":"Alice favourites","items":[{"quoteId":1,"addedAt":"2026-12-09T08:01:33.1052834+00:00"}]}
5. DELETE /api/collections/1/items/1 with Alice's valid token WITHOUT the permission claim (can-edit-quotes)
  HTTP/1.1 403 Forbidden
6. DELETE /api/collections/1/items/1 with an access token that expired 60 s ago
  HTTP/1.1 401 Unauthorized
  WWW-Authenticate: Bearer error="invalid_token", error_description="The token expired at '12/09/2026 08:00:33'"
Bob logged in (different user from Alice: True)
7. POST /api/quotes as Bob
  HTTP/1.1 201 Created
  Location: /api/quotes/2
  {"id":2,"author":"Bob","text":"Second quote"}
8. POST /api/collections/1/items as Bob (has quotes.edit, not the owner: can-modify-own-collection)
  HTTP/1.1 403 Forbidden
9. DELETE /api/collections/1/items/1 as Bob (not the owner)
  HTTP/1.1 403 Forbidden
10. GET /api/collections/1 (public; unchanged; no owner in the response)
  HTTP/1.1 200 OK
  {"id":1,"name":"Alice favourites","items":[{"quoteId":1,"addedAt":"2026-12-09T08:01:33.1052834+00:00"}]}
11. POST /api/auth/refresh with Bob's refresh token t1 (rotates to t2; tokens not shown)
  HTTP/1.1 200 OK
12. POST /api/auth/refresh with t1 again (reuse: revokes the whole chain)
  HTTP/1.1 401 Unauthorized
  {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.2","title":"Unauthorized","status":401,"detail":"Invalid refresh token.","traceId":"00-9fb87bdbf24c99dc60edd9c1c2e7c336-5f472af1c19742a4-00"}
13. POST /api/auth/refresh with t2 (revoked with the chain)
  HTTP/1.1 401 Unauthorized
  {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.2","title":"Unauthorized","status":401,"detail":"Invalid refresh token.","traceId":"00-5675158ec4b599f46e1f42c88f261e07-196e4180aee4af1e-00"}
STATUS SEQUENCE: [401, 201, 201, 200, 403, 401, 201, 403, 403, 200, 200, 401, 401]
```

The tokens in steps 5 and 6 were built and signed with the server's key: step 5 has every claim of Alice's token except `permission`; step 6 has the permission but `exp` 60 seconds in the past. The `error_description` appears because the instance ran in Development. The live run used internal tokens only; Entra behaviour on the same endpoints is covered by the automated tests with in-memory Entra tokens.

## 12. GitHub Actions workflow

`.github/workflows/ci.yml`:

| Setting | Value | Why |
| --- | --- | --- |
| Triggers | `push` to `main`, `day3`, `day3-*` (includes `day3-api-lockdown`); `pull_request` into `main` | Every Day 3 branch and the day's PR are built |
| Permissions | `contents: read` | Least privilege; the job only reads the code |
| Runner, timeout | `ubuntu-latest`, `timeout-minutes: 20` | A hang fails the job instead of running for hours |
| Concurrency | one run per workflow and ref; newer pushes cancel older runs | Saves runner time |
| Actions | Pinned to full commit SHAs: `actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1` (v7.0.1, `persist-credentials: false`), `actions/setup-dotnet@0f4a354dd5547a28c70b7853dbd95d5b67886e73` (v6.1.0, `10.0.x`), `actions/upload-artifact@cf430e030ddbb5b0abf93d22962f4752f3646cd9` (v7.0.2) | Current releases. Each SHA was read with `git ls-remote` from the official repository on 2026-12-09; the tags are lightweight, so the SHA is the release commit, and each equals its major tag. A moved tag cannot change what runs. |
| Steps | `dotnet restore` → `dotnet build --configuration Release --no-restore` → `dotnet test --configuration Release --no-build --logger trx --blame-hang-timeout 5m --blame-hang-dump-type none` → upload `TestResults/**/*.trx` | Restore, Release build and the complete test suite (both test projects in the solution) |
| Failure handling | Default `bash -e` steps; no `continue-on-error`. A build error or any failing test exits non-zero and fails the job. | Failures cannot be hidden |
| Test reports | Upload step has `if: ${{ always() }}`, so TRX files are uploaded even when tests fail (artifact `test-results`, kept 14 days). Only `*.trx` files are uploaded. | Diagnosis |
| Hang diagnostics | `--blame-hang-timeout 5m --blame-hang-dump-type none`: a hung test is stopped and named in the log; no memory dump is written | A dump of the test process can contain in-memory keys and tokens and is not needed to identify the test |
| Secrets | None | Entra stays disabled by configuration; tests use a fake tenant, an in-memory RSA key and a random HS256 key per factory; databases are temporary files under the runner's temp folder; `QuotesApiFactory.RemoveMachineSpecificSources` ignores User Secrets and unprefixed environment variables |

The workflow's commands were run locally (section 10). **It has not run on GitHub yet**, so Linux behaviour is not yet verified.

## 13. PR and CI evidence

| Item | Status |
| --- | --- |
| Push of `day3-api-lockdown` | **Pending** (not pushed; awaiting approval) |
| PR `day3-api-lockdown` → `main` | **Pending** (to be created manually) |
| PR URL | **Pending** |
| CI run URL and result | **Pending** |
| PR marker ("this is solid" / "needs eyes — uncertain about X") | **Pending**, to be decided from the actual CI result |

## 14. Known limitations

- **Access tokens cannot be revoked** before they expire (at most 15 minutes). Logout and reuse detection revoke refresh tokens only. Revoking access tokens would need a deny-list checked on every request.
- **No rate limiting** on login or refresh. BCrypt cost and identical failure responses slow guessing but do not limit it.
- **No HTTPS redirection or HSTS** in the app; TLS is expected from the hosting environment.
- **Refresh does not re-check the user** (there is no disable or delete feature yet).
- **Every internal user holds `quotes.edit`**, and one permission covers quotes and collections.
- **No admin override:** legacy quotes and legacy collections (owner `NULL`) cannot be changed through the API, and ownership cannot be transferred.
- **Old collection owners are gone for good** (migration, by design); rollback cannot restore them.
- **No "list my collections" endpoint**, and GET endpoints are public (any collection can be read by ID).
- **404 vs 403 reveals whether a quote or collection ID exists**; acceptable because both are publicly readable.
- **One unexplained local test-run hang** (section 10), not reproduced in 8 later full runs. The unbounded wait fixed in [section 17](#17-final-review-corrections) is a possible cause but is **not confirmed** as the cause.
- **EF Core's migration lock after a killed process was not tested.** The interrupted-migration tests reproduce the database states an interruption leaves, not a process killed mid-migration.
- **CI not yet run on GitHub**; Linux compatibility of the test suite is unverified until it does.
- **Live HTTP check used internal tokens only**; Entra paths are covered by offline automated tests, and the piece 1 real-tenant evidence predates the collection changes.

## 15. What I learned

- **"Authorize every mutating endpoint" is best enforced by a test, not by review.** Reading endpoint metadata from the running app catches a forgotten `.RequireAuthorization(...)` or a stray `.AllowAnonymous()` the moment it is written, and it found nothing to forgive: collections were the gap.
- **Anonymous is sometimes correct.** Login, refresh and logout carry their own credentials; forcing an access token onto `/refresh` would break the very case it exists for. The exceptions are listed in one place and tested to be exactly those three.
- **Ownership is a resource property, so it needs resource-based authorization**, and the check has to come before anything that reveals the resource or writes to it. One shared owner resolver keeps quotes and collections on identical rules.
- **Never migrate untrusted data into a trusted field.** Converting client-supplied integers into `internal:{n}` owner keys would have turned a past vulnerability into permanent ownership.
- **EF Core's SQLite rebuild is deferred to the end of the migration.** Custom SQL placed "after" `AlterColumn` runs before it. A migration test against a real SQLite file caught it; reading the generated script (`dotnet ef migrations script`) explained it.
- **A green run is not the same as a reliable suite.** An unexplained hang is worth recording and guarding against (`--blame-hang-timeout`, job timeout) rather than ignoring.

## 16. What would break this

| Change | Effect |
| --- | --- |
| Mapping a new POST/PUT/PATCH/DELETE endpoint without `.RequireAuthorization("<policy>")` | Anyone could call it. `EndpointSecurityTests` fails. |
| `.RequireAuthorization()` with no policy name, or `.AllowAnonymous()` on a mutation | Any authenticated (or any) caller could mutate. `EndpointSecurityTests` fails. |
| Adding `OwnerId` back to `CreateCollectionRequest`, or binding the owner from the route or query | Clients could choose their owner. |
| Checking ownership after `AddItem`/`RemoveItem`, or only on the response | The write happens before the 403. |
| Making `Collection.OwnerId` settable, or removing the `Version` concurrency token | Ownership could change between the check and the write. |
| Converting legacy owners to `internal:{n}` | Collections would be handed to whoever has that user ID. |
| Requiring an access token on `/api/auth/refresh` | Clients with an expired access token could never refresh. |
| Removing the reuse check or the write transaction in `RefreshTokenService` | A stolen refresh token could be used alongside the real client. |
| Raising the internal `ClockSkew` or removing `RequireExpirationTime` | Expired or non-expiring tokens would be accepted. |
| Mapping Entra permissions before validation, or dropping the removal of supplied `permission` claims | Unvalidated tokens or token-supplied claims could grant `quotes.edit`. |
| Adding `continue-on-error` to the test step, or removing `--no-build` without a build step | CI could pass with failing or stale tests. |
| Adding secrets to CI, or tests that need real Azure | Forks and PRs could not run CI; secrets could leak through logs. |

## 17. Final review corrections

Independent Copilot review of `8ccd8f7`: **conditional pass**, 0 Critical, 0 High, 1 Medium, 5 Low. Corrections made in the follow-up commit:

| Finding | Correction | Verification |
| --- | --- | --- |
| **Medium:** an interrupted `SecureCollectionOwner` migration could leave `ef_temp_Collections` behind, so the next startup failed (`table "ef_temp_Collections" already exists`) | The first block now reads `Collections`, then runs `DROP TABLE IF EXISTS "ef_temp_Collections"`, then rebuilds ([section 7](#7-database-migration)). The proposed `DROP TABLE IF EXISTS` was evaluated against every interruption point: a leftover temp table can only exist next to an untouched, complete original, so dropping it is safe; the drop is refused when the original is missing. | 3 new tests in `CollectionOwnerMigrationTests` (leftover discarded and original data wins; leftover without the original never dropped; re-run after an unrecorded rebuild). Removing the `DROP TABLE IF EXISTS` line makes the leftover test fail. Removing only the `Collections` check does **not** fail any test: the copy in the same transaction also reads `Collections`, so the failed step rolls the drop back. That shows EF Core runs this step in a transaction; the check is kept as defence in depth that does not depend on it. |
| **Low:** `CommandCancellationInterceptor` waited for `Continue()` with no time limit | `WaitAsync(30 s, cancellationToken)`; on timeout it throws a `TimeoutException` naming the interceptor and `Continue()` | Suite passes. This is a possible cause of the earlier local hang, **not a confirmed one**. |
| **Low:** no repository-root `.gitignore` for test output (CI writes `TestResults/` at the root) | Root `.gitignore`: `TestResults/`, `*.trx`, `Sequence_*.xml`, `*.dmp`, coverage files, `bin/`, `obj/`, local databases, `.env`, `appsettings.Local.json` | Nothing unexpected is ignored or untracked |
| **Low:** hang diagnostics could write memory dumps into the uploaded artifact | `--blame-hang-dump-type none`; artifact path narrowed to `TestResults/**/*.trx` | The workflow's test command was run locally (below) |
| **Low:** actions referenced by moving major tags | Pinned to full commit SHAs with release comments ([section 12](#12-github-actions-workflow)) | SHAs read from the official repositories with `git ls-remote` |

**Actual results after the corrections** (2026-12-09, .NET SDK 10.0.404, Windows 11, run once):

```
dotnet build QuotesApi.slnx -c Release
    0 Warning(s)
    0 Error(s)

dotnet test QuotesApi.slnx --configuration Release --no-build --logger "trx;LogFilePrefix=test-results" --results-directory <temp> --blame-hang-timeout 5m --blame-hang-dump-type none
    Passed!  - Failed: 0, Passed:  54, Skipped: 0, Total:  54 - Tests.Domain.dll (net10.0)
    Passed!  - Failed: 0, Passed: 337, Skipped: 0, Total: 337 - QuotesApi.Tests.dll (net10.0)
```

**391 tests, all passed.** The CI workflow has still not run on GitHub; the PR and CI evidence in [section 13](#13-pr-and-ci-evidence) remain pending.
