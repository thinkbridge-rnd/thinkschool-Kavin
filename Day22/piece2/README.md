# Day 22, Piece 2: KeyGate (capstone kickoff: design + scaffold)

**Assignment:** pick a real product slice, design it as a modular monolith (Clean Architecture,
not microservices), scaffold the solution, and write a one-page design covering bounded
contexts, the core aggregate and the asynchronous flows.

**Product:** KeyGate, an API key and usage management platform. A developer registers an
application (an *API client*), receives API keys for it, and a service can check whether a
presented key is valid.

**Branch:** `day22-piece2-keygate` (based on `origin/day21-piece1-hybridcache`, independent of
Day 22 Piece 1). **Repository:** `https://github.com/thinkbridge-rnd/thinkschool-Kavin`. The
branch was not pushed when this README was written.

> **Status in one line.** The scaffold, the **Access** module (aggregate, persistence,
> migration, endpoints) and the architecture tests are **implemented and tested locally**.
> **Usage** and **Notifications** are **design only**: their projects are empty scaffolds.
> No KeyGate test has run in GitHub CI.

---

## 1. Design at a glance (the one-page design)

**Bounded contexts**

| Module | Owns | State |
|---|---|---|
| **Access** | Developer ownership of API clients; API keys (generate, validate, revoke) | **Implemented** |
| **Usage** | Usage batches, quota configuration, quota threshold detection | Scaffold only. Design in section 11 |
| **Notifications** | Quota warning delivery, notification history, retry and status | Scaffold only. Design in section 11 |

**Core aggregate:** `ApiClient` (root) with its `ApiKey` entities. Rules: at most **three
active keys**; expired keys do not count; revocation is permanent; every key change raises the
aggregate `Version` (optimistic concurrency); only the owner can manage the client.

**Asynchronous flows (planned, not built):**
1. *Usage tracking:* a usage batch is stored durably, acknowledged, and processed later by a
   background worker (idempotent by `BatchId`). The quota is **soft**: going over it never
   blocks a request.
2. *Quota warning:* when processing a batch crosses a threshold, a message is written to a
   **transactional outbox** owned by Usage, in the same transaction as the counters. Usage never
   calls Notifications: a host-level dispatcher routes the event (see section 11), and
   Notifications delivers it on its own with `Pending`, `Sent` and `Failed` states and bounded retries.

**Architecture (implemented parts in bold):**

```
                      HTTP
                       |
              +--------v---------+
              |   KeyGate.Api    |  host: composition root, authentication scheme,
              |   (own host)     |  migrations at start-up, /health
              +--+------+------+-+
                 |      |      |
        +--------v-+ +--v-----+ +v--------------+
        |  ACCESS  | | Usage  | | Notifications |   no references between modules
        |**built** | | scaffold| | scaffold      |   (checked by tests)
        +--------+-+ +--+-----+ +-+-------------+
                 |      |         |
              +--v------v---------v--+
              | KeyGate.SharedKernel |  IClock, AggregateRoot, IIntegrationEvent
              +----------------------+

  Inside Access:  Endpoints -> Application -> Domain   (Infrastructure implements the
                  Application's repository port; Domain depends on nothing)
```

KeyGate is a **separate application** from the Quotes API that lives in the same repository: its
own solution file, host, configuration, database and migrations, and no reference in either
direction.

---

## 2. Scope

**Implemented and tested:** the solution scaffold; the `ApiClient` aggregate; API key
generation and hashing; SQLite persistence with a real EF Core migration and optimistic
concurrency; endpoints to register a client, create and revoke keys, and validate a key;
ownership enforcement; a development-only authentication scheme; architecture tests.

**Not implemented:** real authentication (JWT), the Usage module, the Notifications module, any
quota processing, any outbox, SQL Server support, any CI workflow for KeyGate, deployment
artefacts (no container image or infrastructure files for KeyGate).

## 3. Project structure and dependency rules

Source lives in `Day22/piece2/KeyGate/`; open `KeyGate.slnx` there.

```
Day22/piece2/
  README.md                          this file
  evidence/                          real outputs (section 9)
  KeyGate/
    KeyGate.slnx                     own solution; NOT part of QuotesApi.slnx
    KeyGate.SharedKernel/            IClock, SystemClock, AggregateRoot, IIntegrationEvent
    KeyGate.Access/                  Domain/ Application/ Infrastructure/Persistence/ Endpoints/
    KeyGate.Usage/                   UsageModule.cs only (scaffold)
    KeyGate.Notifications/           NotificationsModule.cs only (scaffold)
    KeyGate.Api/                     host, Program.cs, authentication handlers, appsettings
    KeyGate.Tests.Unit/              domain, application and architecture tests
    KeyGate.Tests.Integration/       real host, real SQLite, real migration
```

**Seven projects** (five source, two test). Allowed references:

| Project | May reference |
|---|---|
| SharedKernel | nothing |
| Access, Usage, Notifications | SharedKernel only |
| Api | the three modules and SharedKernel |
| Tests.Unit | SharedKernel and the three modules |
| Tests.Integration | Api |

Nothing references `QuotesApi`, and `QuotesApi` does not reference KeyGate.

**Why one project per module, and not one per layer.** Layer-per-project (Domain, Application,
Infrastructure, Contracts for each module) would be nine or more near-empty projects for a
kickoff. One project per module still makes module boundaries a *compile-time* fact: adding a
reference from one module to another is a visible change in a `.csproj`. The trade-off is that
the layering *inside* a module is not enforced by the compiler.

**How the rules are enforced** (`KeyGate.Tests.Unit/Architecture/`, 28 tests):
- project references read from the `.csproj` files (catches a declared reference);
- compiled assembly references (catches real coupling; the compiler drops unused references);
- a source scan that `Access/Domain/` never mentions `Microsoft.AspNetCore` or
  `Microsoft.EntityFrameworkCore`, with tests proving the scan itself detects violations.

Limit: only the *Domain* layering rule is tested. Application must not use EF Core is a
convention, not a test.

## 4. The `ApiClient` aggregate and its business rules

In `KeyGate/KeyGate.Access/Domain/`: `ApiClient.cs` (root), `ApiKey.cs` (entity),
`ApiKeySecret.cs`, `IssuedApiKey.cs`.

| Rule | How it is met |
|---|---|
| At most **three active keys** | `AddKey` throws `ApiKeyLimitReached` at three active keys |
| **Expired keys do not count** | a key is expired when `expiresAt <= now`: the instant of expiry is already expired |
| **Revoked keys do not count** | a revoked key is not active |
| **Revocation is permanent** | `RevokedAtUtc` is set once and never cleared; no un-revoke method exists |
| Repeated revoke is safe | a second revoke is a no-op: keeps the first timestamp and does not change the version |
| **Every key change raises `Version`** | +1 on each key added and each real revoke; failed operations change nothing |
| **Only the owner manages the client** | `AddKey` and `RevokeKey` take the acting developer id and throw `NotOwner` otherwise |
| Expiry must be in the future | else `InvalidExpiry` |
| Name | required, trimmed, at most 100 characters |

The domain takes `now` as a parameter (the application supplies it from `IClock`), so the tests
use a fake clock and never read real time. Rule violations throw `AccessDomainException` with a
stable `AccessErrorCode`; bad arguments throw `ArgumentException`.

## 5. API keys: generation, hashing, validation, revocation

- **Generation:** 32 bytes from `RandomNumberGenerator` (256 bits from the operating system's
  CSPRNG), formatted `kg_` + base64url, 46 characters in total.
- **Storage:** only the **SHA-256 hash** (64 lowercase hex characters) is stored. Plain SHA-256,
  with no salt or work factor, is enough because the input is a 256-bit random value, not a
  password. A unique index on `KeyHash` is also the lookup path.
- **Shown once:** the raw key exists only in the response that creates it (with
  `Cache-Control: no-store`). `IssuedApiKey.ToString()` is redacted so that logging the value
  does not leak it.
- **Validation:** `POST /keys/validate` with the key in an `X-Api-Key` header. The service
  hashes it and looks up the hash. It is **never cached**, so a revoked key stops working on
  the next request (tested). Unknown, expired, revoked and missing keys all receive the same
  `401` response, so the response reveals nothing. If the database fails, the answer is **`503`**
  for both valid and unknown keys (fail closed: the service cannot tell, so it neither accepts
  nor rejects).
- **Revocation:** `DELETE /clients/{clientId}/keys/{keyId}`, idempotent.

## 6. Ownership and optimistic concurrency

**Ownership.** The developer id comes **only** from the authenticated identity (the
`developer_id` claim). No request body has a developer id field; a test sends one anyway and
shows it is ignored. The aggregate checks the id against the owner as well, so no management
call can skip the rule. A non-owner and an unknown client both get `404`, so client ids cannot
be probed.

**Concurrency.** `ApiClient.Version` is the EF Core concurrency token, so every update is
`WHERE Id = @id AND Version = @loadedVersion`. The domain raises `Version` on every key change,
so a key change always rewrites the parent row, and two concurrent changes cannot both succeed.
The loser gets `ConcurrencyConflictException`, returned as `409`. It is never retried blindly.
This protects the three-key limit when two requests race for the last slot:

- a deterministic test loads the same client in two contexts, saves one, and checks the second
  save is rejected and nothing is lost;
- an HTTP test races two key creations on a file database and checks exactly one `201` and one
  `409`, with three keys stored.

## 7. Persistence and migration strategy (SQLite)

- **Own database.** KeyGate does not share a database or `DbContext` with the Quotes API.
  Connection string: `ConnectionStrings:KeyGateAccess` (default `Data Source=keygate-access.db`).
- **One `DbContext` per module** (`AccessDbContext`), tables prefixed `access_`, and its own
  migrations history table `__access_migrations_history`. Usage and Notifications would get
  their own contexts, so modules never share tables and there are no foreign keys across modules.
- **Tables** (`evidence/migration-script.sql`): `access_api_clients` (with `Version INTEGER`)
  and `access_api_keys` (with the unique `KeyHash` index and a cascading foreign key).
- **Migration:** `InitialAccess`, created with `dotnet ef`, applied at start-up with
  `MigrateAsync` (the same convention as the Quotes API). A failure stops the host. A test
  checks the applied migration matches the model with no pending changes.
- **Provider notes.** SQLite is the only provider in this piece. It cannot compare
  `DateTimeOffset` values in SQL, so expiry is evaluated in memory on the loaded key. Guids and
  dates are stored as `TEXT`. **SQL Server is not supported or tested** (section 12).

## 8. API endpoints

Endpoint errors use `application/problem+json`, except a `401` for a missing identity, which has an empty body. The examples are real responses
captured from a running host (`evidence/api-walkthrough-local.txt`); raw keys are redacted.

| Method and path | Who | Success | Errors |
|---|---|---|---|
| `POST /clients` | authenticated developer | `201`, `Location` header | `401`, `400` (blank name, over 100 characters) |
| `POST /clients/{clientId}/keys` | owner | `201`, raw key once | `401`, `404` (unknown or not owner), `409` (limit, or changed by another request), `400` (expiry not in the future) |
| `DELETE /clients/{clientId}/keys/{keyId}` | owner | `204` (also when already revoked) | `401`, `404` |
| `POST /keys/validate` | anyone holding a key (header `X-Api-Key`) | `200` | `401` (invalid), `503` (database down) |
| `GET /health` | anonymous | `200 Healthy` | |

Any database failure on the management endpoints is also `503`. Any other unexpected error goes
to the exception-handler middleware (expected `500`); that path is not covered by a test.

**Register a client**
```
POST /clients        X-Developer-Id: 3f2b8c1e-6a4d-4b7e-9c10-5d2a7e8f9b01
{"name":"Billing service"}

201 Created
Location: /clients/c3bbaed0-73c8-4c55-af16-40f7dddb0217
{"id":"c3bbaed0-73c8-4c55-af16-40f7dddb0217","name":"Billing service","version":0}
```

**Create a key** (optional `{"expiresAtUtc":"2099-01-01T00:00:00Z"}`)
```
POST /clients/c3bbaed0-73c8-4c55-af16-40f7dddb0217/keys

201 Created
Cache-Control: no-store
{"keyId":"56cf587c-c3d5-47c6-aee7-dd285fbd8b9e","apiKey":"kg_<redacted>","expiresAtUtc":null}
```

**Validate a key**
```
POST /keys/validate        X-Api-Key: kg_<redacted>

200 OK
{"clientId":"c3bbaed0-73c8-4c55-af16-40f7dddb0217","keyId":"56cf587c-c3d5-47c6-aee7-dd285fbd8b9e","expiresAtUtc":null}
```

**Invalid, fourth key, non-owner**
```
POST /keys/validate (unknown or revoked key)  -> 401 {"title":"The API key is not valid.","status":401,...}
POST .../keys (fourth active key)             -> 409 {"title":"The client already has the maximum number of active API keys.",...}
POST .../keys (another developer)             -> 404 {"title":"The client or key was not found.",...}
DELETE .../keys/{keyId} (owner)               -> 204
```

## 9. Authentication: development-only scheme and production limits

**There is no real authentication yet.** JWT bearer is not implemented, and no identity
provider, issuer, audience or signing key has been invented. Instead:

- **Production (and every non-Development environment) is fail-closed.** The host's default
  scheme authenticates nobody, so every management endpoint answers `401`. Secure by default:
  any endpoint without its own rule requires an authenticated caller. Only `/health` and
  `/keys/validate` are anonymous.
- **Development only:** a header scheme, `X-Developer-Id: <guid>`, becomes the `developer_id`
  claim so the endpoints can be tried by hand. It is registered **only** when
  `ASPNETCORE_ENVIRONMENT` is exactly `Development`, and the host logs a warning when it is on.
  It is not authentication: anyone who can send the header can act as any developer. Ownership is
  still enforced. See `KeyGate/KeyGate.Api/DEVELOPMENT-AUTHENTICATION.md`.
- **Tests** use a separate test scheme (`X-Test-Developer-Id`) that exists only in the test
  project.
- **Future JWT work** must map the identity provider's subject to the `developer_id` claim; the
  Access module reads only that claim. The provider, issuer, audience and keys are open decisions.

Residual risk: the header scheme depends on the environment name alone. A deployment
mistakenly started as `Development` would be open. An extra guard (for example a required
configuration flag) was not added.

**Try it** (from `Day22/piece2/KeyGate`; `launchSettings.json` sets Development on port 5281;
the first run creates `keygate-access.db` in the current directory, which git ignores):
```bash
dotnet run --project KeyGate.Api
curl -X POST http://localhost:5281/clients \
  -H "X-Developer-Id: 3f2b8c1e-6a4d-4b7e-9c10-5d2a7e8f9b01" \
  -H "Content-Type: application/json" -d '{"name":"Billing service"}'
```
The curl line is bash syntax (checked with this exact command, which returned `201`). In
PowerShell the quotes are mangled, so put the body in a file and send `--data-binary @body.json`.

## 10. Test strategy and actual local results

All results below are **local** (Windows, .NET SDK 10.0.404, 2027-01-01). **They were not run in
GitHub CI.**

```bash
cd Day22/piece2/KeyGate
dotnet restore KeyGate.slnx
dotnet build KeyGate.slnx --configuration Release --no-restore
dotnet test KeyGate.slnx --configuration Release --no-build \
  --logger "trx;LogFilePrefix=test-results" --results-directory TestResults \
  --blame-hang-timeout 5m --blame-hang-dump-type none
```

| Result | Value |
|---|---|
| Build (Release) | succeeded, **0 warnings, 0 errors** |
| `KeyGate.Tests.Unit` | **86 passed**, 0 failed, 0 skipped (579 ms) |
| `KeyGate.Tests.Integration` | **52 passed**, 0 failed, 0 skipped (3 s) |
| Total | **138 passed** |

| Test class | Tests | What it checks |
|---|---|---|
| `ApiClientTests` | 27 | the aggregate rules, versioning, ownership, hash-only storage |
| `ApiKeySecretTests` | 8 | key entropy and format, SHA-256 known value, uniqueness |
| `ApiKeyServiceTests` | 22 | how domain rules become outcomes; non-owner looks like not-found; key looked up by hash only |
| `ProjectReferenceRulesTests` | 13 | allowed project references, including QuotesApi independence both ways |
| `AssemblyReferenceRulesTests` | 7 | compiled references between modules |
| `DomainPurityTests` | 8 | Domain free of ASP.NET Core and EF Core, and the scanner itself |
| `FakeClockTests` | 1 | the test clock |
| `AccessAuthenticationTests` | 13 | 401 without identity, ignored body developer id, production closed |
| `AccessKeyManagementTests` | 14 | create and revoke, limit, expiry, versions, ownership, 503 |
| `AccessKeyValidationTests` | 7 | 200/401, expiry, no caching, identical 401s, 503 and recovery |
| `AccessPersistenceTests` | 4 | migration matches model, lost-update rejected, round trip, unique hash |
| `AccessConcurrencyTests` | 1 | two racing creations: one `201`, one `409`, limit holds |
| `DevelopmentHeaderAuthenticationTests` | 12 | header works only in Development |
| `HealthEndpointTests` | 1 | host starts and `/health` answers |

**Approach.** Unit tests for isolated logic; integration tests through the real host with the
real migration, real middleware and real SQLite (one isolated in-memory database per test, a
temporary file database for the concurrency test, because shared-cache in-memory SQLite
behaves differently for concurrent writers). A fake `IClock` controls time. A switch that fails
the connection simulates a database outage. The integration tests mock nothing they verify; the only doubles are the clock, the test authentication scheme and the connection-failure switch.

**Mutation checks.** Thirty-two deliberate breaks of the production code were made by hand
(limit, expiry boundary, version increments, hash storage, ownership, status codes, the
concurrency token, the environment gate) and each was caught by a test. They are manual, were
not re-run for this README, and are recorded in `evidence/mutation-checks-local.md`. One honest
finding: the HTTP race test alone did not detect a missing concurrency token; the deterministic
repository-level test does.

**Evidence files** (`Day22/piece2/evidence/`): `build-release-local.txt`,
`test-results-local.txt` (console output plus the per-class counts from the TRX files),
`api-walkthrough-local.txt` (17 real requests, including the Production `401`),
`migration-script.sql`, `mutation-checks-local.md`.

## 11. Usage and Notifications: what is built and what is planned

**Built:** `KeyGate.Usage` and `KeyGate.Notifications` each contain a project file and a module
class whose registration method adds nothing. `SharedKernel` defines an `IIntegrationEvent`
contract (`EventId`, `OccurredAtUtc`) that nothing uses yet. **No quota, usage, outbox, relay,
notification, retry or worker code exists.** The rest of this section is a **plan**, not a
description of the code.

**Planned: Usage (async tracking).**
1. `POST` a usage batch with a `BatchId`. The key is validated through Access (by the host, so
   Usage never references Access) and the raw batch is stored durably, with `BatchId` as the
   primary key. A repeated `BatchId` is accepted as already received. The answer is `202`.
2. A background worker later applies the batch to the counters. Acknowledging only after the
   durable write avoids losing counts on a restart (the Day 18 job queue had that weakness).
3. **Quota is soft:** crossing it never rejects a request. When a configured threshold is
   crossed, an outbox message is written in the **same transaction** as the counter update.
   Threshold values are not decided.

**Planned: Usage to Notifications communication.** *None of this exists in code yet: there is no
outbox, no event type, no dispatcher and no handler.*

The rule is that **Usage and Notifications never reference or call each other directly**. They
meet only through contracts in `KeyGate.SharedKernel` and a dispatcher in the host (the
architecture tests already enforce the no-reference part):

```
  Usage                       KeyGate.Api (host)                 Notifications
  -----                       ------------------                 -------------
  counters + outbox row  -->  event dispatcher  --------------->  event handler
  (one transaction)           routes by event type               creates a Pending
  relay reads pending rows    (knows both modules,               notification
  and publishes via the       holds no business logic)           delivery worker sends it
  SharedKernel abstraction                                       (Sent / retry / Failed)
            \___________ both depend only on SharedKernel contracts ___________/
```

1. **Contracts in SharedKernel** (planned): the event types that cross a module boundary (for
   example a quota-threshold-reached event carrying an `EventId`), a publisher abstraction that
   Usage calls, and a handler abstraction that Notifications implements. Only
   `IIntegrationEvent` exists today, and nothing uses it.
2. **Usage owns the transactional outbox** (planned): its own `usage_` table, written in the
   **same transaction** as the counter update, so a quota crossing is never recorded without its
   event and never lost. A relay inside Usage reads pending rows and hands each one to the
   publisher abstraction. It marks a row processed only after the dispatcher reports success.
   Delivery is at-least-once.
3. **A host-level dispatcher routes the event** (planned): it lives in `KeyGate.Api`, the only
   project that references every module. It receives a published event, finds the handlers
   registered for that event type and calls them. It only routes; it contains no business logic.
   This is how the modules stay decoupled while running in one process.
4. **Notifications handles delivery independently** (planned): its handler stores one
   notification per `EventId` (a unique index makes redelivery safe), starting as `Pending`, in
   Notifications' own tables. "Handled" therefore means *stored*, not *sent*. A separate delivery
   worker in Notifications then sends it, moving it to `Sent`, or records a failed attempt with
   an attempt count and a next-try time and, after a maximum number of attempts, marks it
   `Failed`. Retries are bounded and never blind. A slow or failing delivery never blocks Usage
   and never changes the outbox.
5. **Why idempotency, not one transaction:** the outbox row and the notification row live in
   different contexts, so one transaction cannot cover both. Correctness comes from
   at-least-once delivery plus the unique `EventId`.

## 12. Known limitations

- **No real authentication.** No JWT; the development header is not authentication (section 9).
- **No SQL Server support or verification.** The concurrency and migration behaviour is
  verified on SQLite only. The optimistic-concurrency token and the unique index are standard
  EF Core features, but SQLite and SQL Server differ in locking, error codes, date precision and
  collation, so SQL Server must get its own tests (ideally Testcontainers) before it is used.
- **No dedicated CI.** The existing `.github/workflows/ci.yml` builds and tests
  `QuotesApi.slnx` only. It does **not** build or run KeyGate, and KeyGate was intentionally
  kept out of `QuotesApi.slnx`. Every KeyGate result here is local. A separate KeyGate workflow
  can be added later. Nothing in this piece claims a passing GitHub run.
- **Usage, Notifications, quota processing and the outbox are not implemented** (section 11).
- **Malformed JSON returns `500` in Development (defect, not fixed).** Observed by hand with an
  invalid body on `POST /clients`: the framework rethrows the bad-request exception in
  Development and the exception handler turns it into `500` (the log shows
  `BadHttpRequestException ... Failed to read parameter`), where `400` is correct. It was not
  tested in other environments, and with the fail-closed `401` in front it is not reachable
  there today; once real authentication exists it should be re-checked. No automated test
  covers malformed bodies. A fix (map that exception to `400`) needs an application change and
  is left for review.
- **No coverage measurement** was run for KeyGate.
- **No rate limiting** on `/keys/validate`. Keys carry 256 bits of randomness, but nothing
  throttles requests.
- **No list or get endpoints**, so a developer cannot yet view clients or keys; keys are never
  deleted, only revoked or expired.
- **Validation loads all keys of the matching client.** Small today; revoked and expired keys accumulate.
- **Start-up migration** means the host needs write access to its database at start.
- **No deployment artefacts** (container image, infrastructure) for KeyGate.
- **Layering inside Access** is tested only for Domain purity.
- `SystemClock` is fully qualified in `Program.cs` because ASP.NET Core defines a type with the
  same name.

## 13. What would break this

- Adding a project reference between modules, or from KeyGate to QuotesApi: the architecture tests fail.
- Removing `IsConcurrencyToken()` or the `Version` increment: lost updates could exceed three active keys (the repository race test fails).
- Changing the environment gate in `Program.cs`: the header scheme could open a deployed service.
- Caching key validation: a revoked key would keep working (the validation test fails).
- Running a model change without a migration: the host refuses to start.
- Moving to SQL Server without new tests: concurrency and date behaviour are unverified.

## 14. Development note

This piece was built with Claude Code as an assistant, in reviewed phases (scaffold,
architecture tests, domain, persistence and endpoints, development authentication, this
README), each approved before the next started. `CLAUDE.md` governs how the assistant works in
this repository. Follow the programme's AI-use rules when submitting.

## 15. Submission checklist

| Required | Where |
|---|---|
| Repository URL | section header; push and create the pull request only when approved |
| Design | section 1 (one page) and sections 2 to 13 |
| Scaffolded layout | section 3 and `Day22/piece2/KeyGate/` |
| Protected files unchanged | `QuotesApi.slnx`, `.github/`, `CLAUDE.md`, all of `QuotesApi/` |
