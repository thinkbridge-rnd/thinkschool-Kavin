# Architecture improvements

Branch: `arch-quote-creation-service` (from `day5-smoke-test-reflection`, which contains `main` at `34a77a3`). Proposed in pull request #28.

## Approved improvement: `QuoteCreationService`

**Before:** the `POST /api/quotes` lambda resolved the owner, called `Quote.Create`, mapped errors, saved and built the 201. The create-and-save workflow could only be tested over HTTP.

**After:** `Services/QuoteCreationService.cs` (concrete, scoped, depends only on `IQuoteRepository`) runs `Quote.Create`, then saves only on success. The endpoint still owns the HTTP concerns:

- owner from validated claims (403 if none);
- mapping `DomainError`s to the same `ValidationProblem` (`author` / `text` keys, same messages);
- the 201 and `Location`.

`Quote.Create` and all invariants are unchanged. The `CancellationToken` is passed through. No interface was added: there is one implementation and no test needs to substitute it (the integration tests use the real host).

```mermaid
flowchart LR
    C[Client] --> A[Auth + Authorization<br/>JWT / Entra, can-edit-quotes]
    A --> E[QuoteEndpointExtensions<br/>POST /api/quotes]
    E -->|owner from claims| O[IOwnerResolver]
    E -->|request, ownerId, ct| S[QuoteCreationService<br/>NEW, scoped]
    S -->|validate + build| D[Quote.Create<br/>domain invariants]
    S -->|CreateAsync, 1 INSERT| R[IQuoteRepository]
    R --> DB[(QuoteDbContext<br/>SQLite / SQL Server)]
    E -.->|errors to ValidationProblem| C
    EM[ExceptionMiddleware] -.-> E
```

GET and DELETE quote endpoints, collection endpoints and auth endpoints are unchanged.

## Rejected, with reasons

| Proposal | Decision | Reason |
|---|---|---|
| `CollectionService` | **Superseded (Day 2 piece 2 resubmission)** | Originally rejected because `AddCollectionItemEndpoint` already held the add-item workflow. The Day 2 mentor could not find a service layer, and GET, create and delete were inline in endpoint lambdas. `CollectionService` now owns all four operations (see `Day2/piece2/README.md`); `AddCollectionItemEndpoint` was removed. |
| `QuoteInputValidator` | Not justified | No request validation is embedded in the endpoint. The rules live in `Quote.Create`. A separate validator would duplicate them or split the invariants out of the aggregate. |
| `IQuoteCreationService` | Not justified | A single implementation and no substitution need. (`ICollectionService` was added in Day 2 piece 2: the service tests substitute the repositories, and the interface is the explicit application-layer contract the endpoints depend on.) |
| `OrderPricingOptions` | Not applicable | There is no Order or pricing code in this repository. Historical assessments are untouched. |

## Verification (all local; no CI claim)

| Check | Before | After |
|---|---|---|
| Release build | 0 warnings, 0 errors | 0 warnings, 0 errors |
| `Tests.Domain` | 29 | 29 |
| `Quotes.Tests.Unit` | 255 | 265 (+10, `QuoteCreationServiceTests`) |
| `Quotes.Tests.Integration` | 417 | 421 (+2 `QuoteCreateQueryCountTests`, +1 `ConcurrentQuoteCreationTests`, +1 `CancellationTests.CreateQuote_CancellationReachesEfCoreAndSavesNothing`) |
| `Quotes.Tests.SqlServer` (Docker) | 19 | 19 |
| **Total passing** | **720** | **734**, 0 failed |
| Coverage, all 4 projects merged (`covmerge.py`, same method both times; excludes test projects and migrations) | lines 98.35% (2793/2840), branches 94.53% (380/402) | lines 98.35% (2803/2850), branches 94.55% (382/404) (unchanged by the two reliability tests, which add no application lines) |
| DB commands, valid `POST /api/quotes` | 1 (`INSERT INTO "Quotes"`), measured on the pre-change code | 1 |
| DB commands, invalid POST | 0 | 0 |

- **Query-count test:** it is permanent, in `QuoteCreateQueryCountTests`. It was written and passed on the unchanged code first.
- **Mutation checks (each reverted):** removing the save line failed 3 unit tests and 1 query-count test. Passing `CancellationToken.None` to the repository failed the new cancellation test.
- **Reliability tests:** the cancellation test uses the existing deterministic `CommandCancellationInterceptor` (no delays) and asserts no row is saved. The concurrency test sends 10 overlapping POSTs to one host on a file-backed SQLite database (production-like write locking) and asserts 201 each, distinct IDs, stored values and the caller as owner. Both passed 8 consecutive runs.
- **Not measured:** wall-clock performance. The change adds one method call and no I/O, and no timing claim is made.
- **Coverage figure:** a union of line and branch hits per file and line across the four coverage reports, so it is comparable only with itself.

## Security and regression review

- **Authorization:** the `can-edit-quotes` policy metadata is untouched.
- **Ownership:** the owner is still derived only from validated claims in the endpoint. `ownerId` is a separate service parameter, and the request body has no owner field.
- **Authentication, refresh tokens and middleware:** no files changed in those areas.
- **Database:** no schema or migration files changed.
- **Dependencies and config:** no new packages, no CI, Docker or Azure files changed.
- **Telemetry:** the quote-create path had no custom logging or spans, so none were changed.
- **DI:** the service is scoped over scoped repositories (no captive dependency). The existing `ValidateScopes`/`ValidateOnBuild` host tests pass.

## Rollback

Before any rollback, run `git status --short` and `git diff` and make sure unrelated local work is committed or saved elsewhere. Never roll back a whole directory.

**After the change is committed (preferred, non-destructive):** find the commit with `git log --oneline -- QuotesApi/Services/QuoteCreationService.cs`, then run `git revert <commit-sha>`. This adds a new commit that undoes the change and keeps history intact. Re-run the build and the test suite afterwards.

**Before it is committed:** the change touches only these files, so undo them one by one, after reviewing the diff:

- Modified: `QuotesApi/Extensions/QuoteEndpointExtensions.cs`, `QuotesApi/Extensions/InfrastructureExtensions.cs` and `QuotesApi/Quotes.Tests.Integration/CancellationTests.cs` (one added test). Restore each by exact path (`git restore -- <path>`), after confirming with `git diff <path>` that it holds only this change.
- New (untracked): delete `QuotesApi/Services/QuoteCreationService.cs`, `QuotesApi/Quotes.Tests.Unit/Services/QuoteCreationServiceTests.cs`, `QuotesApi/Quotes.Tests.Integration/QuoteCreateQueryCountTests.cs` and `QuotesApi/Quotes.Tests.Integration/ConcurrentQuoteCreationTests.cs` by exact path.
- Leave `ARCHITECTURE_IMPROVEMENTS.md` or delete it separately, as you prefer.

## How to explain it

"I moved the create-and-save workflow out of the endpoint lambda so it can be unit tested without HTTP. The domain still owns every validation rule, and the endpoint still owns HTTP. I did not add an interface, a validator or a collection service, because the existing code already covered those needs."
