# Targeted mutation checks (manual, local)

Each row is one deliberate break of the production code (or project file), made by hand during
development, followed by a test run and an exact restore of the file. They are **not** an
automated test, were **not** re-run for this evidence file, and are recorded here from the
runs observed in the development sessions. Counts are the number of tests that failed with
the break in place (every row was caught; the full suite passed again after each restore).

## Phase 2: architecture boundaries (6)

| Break | Caught by |
|---|---|
| Access project references Usage | `ModuleProject_ProjectReferences_AreOnlySharedKernel` |
| Notifications project references QuotesApi | `KeyGateProject_..._NeverTargetQuotesApi` and the only-SharedKernel test |
| `KeyGate.slnx` lists the QuotesApi project | `KeyGateSolution_ProjectPaths_NeverIncludeQuotesApi` |
| SharedKernel references Access | SharedKernel and only-SharedKernel tests |
| A Domain file mentions EF Core | domain purity test |
| Access compiled against Usage (real member use) | `AssemblyReferenceRulesTests` and the project-reference test |

Not mutation-tested: "QuotesApi must not reference KeyGate" (QuotesApi files were not touched).

## Phase 3: Access domain (11)

| Break | Failing tests |
|---|---|
| Max active keys 3 -> 4 | 4 |
| Expiry comparison `<=` -> `<` | 1 |
| Expired keys counted as active | 2 |
| `AddKey` forgets the version increment | 8 |
| `RevokeKey` forgets the version increment | 3 |
| Raw key stored instead of its hash | 1 |
| Revocation not permanent / not idempotent | 2 |
| Owner check removed from `RevokeKey` | 1 |
| Key generator returns all-zero bytes | 2 |
| Hash truncated to 32 characters | 2 |
| `IssuedApiKey.ToString` prints the raw key | 1 |

## Phase 4: persistence and endpoints (11)

| Break | Failing tests |
|---|---|
| `Version` no longer an EF concurrency token | 1 (the repository race test) |
| Validation ignores expiry | 3 |
| Database errors not mapped to 503 | 2 |
| Developer id not taken from the identity | 7 |
| Concurrency conflict not translated | 2 |
| Not-found answered as 403 | 6 |
| Database outage answered as 401 | 2 |
| Key ids not `ValueGeneratedNever` | 17 |
| Validate endpoint requires a login | 6 |
| Raw-key response cacheable | 1 |
| Unique index dropped from the model | all 40 (the host refuses to start with pending model changes) |

Finding: with the concurrency token removed, the HTTP race test still passed because the race
window is tiny. The deterministic repository-level test is what guards the token.

## Development-only header scheme (4)

| Break | Failing tests |
|---|---|
| Scheme registered in every environment (default stays closed) | 2 |
| Header scheme enabled everywhere | 5 |
| Enabled in every non-Production environment | 3 |
| Handler accepts a missing or malformed header | 2 |

The handler's empty-GUID branch could not be mutation-tested on its own: the endpoint also
rejects an empty `developer_id`, so the request is refused either way.
