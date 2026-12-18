# Piece 2 - Authentication code at 80% coverage, with meaningful regression tests

## 1. Assessment requirements

- Reach at least **80% line coverage** for the authentication and authorization code built on Day 3.
- Measure with `dotnet test --collect:"XPlat Code Coverage"`; inspect every uncovered line and branch.
- For each gap: add a meaningful regression test, remove genuinely dead code (after approval), or document why it stays.
- No artificial tests, no excluding valid code, no weakening authentication or authorization, no real Azure calls, no real secrets, no change to the global 70% CI gate.

**Evidence status.** Test counts, coverage percentages and mutation results below are **local** (Windows, Docker Desktop, 2026-12-10). **GitHub Actions** passed all three CI jobs on [PR #16](https://github.com/thinkbridge-rnd/thinkschool-Kavin/pull/16) (section 4.1). The CI run proves that every job and the 70% overall coverage gate passed. The authentication-specific CI coverage was read later from the run's artifacts (section 12.1: 689 of 690 lines, 172 of 172 branches). CI test counts were not read, so they are not claimed here.

| Item | Result |
| --- | --- |
| Authentication line coverage | **97.97% before, 99.85% after** (truncated; 99.86% rounded) (676 → 689 of 690 lines); requirement 80%: **met** (it was already met before this piece) |
| Authentication branch coverage | **93.60% before, 100% after** (161 → 172 of 172) |
| Overall `QuotesApi` line coverage | 97.78% → **98.36%** (2517 → 2532 of 2574) locally; the 70% gate is unchanged and **passed in CI** |
| GitHub Actions | **Passed**: [run #27](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/48487798840) (`pull_request`, PR #16), all three jobs (section 4.1) |
| Tests | 532 → **556 passed**, 0 failed, 0 skipped (24 new test cases) |
| Production code | **Unchanged** (no bug found; no code removed) |
| Mutation checks | **7 of 8 mutations detected**; the one survivor is a documented redundant guard (section 7) |

The goal was regression protection, not the percentage: the baseline already exceeded 80%. The most important new test protects a production-safety check that no existing test protected (section 8).

## 2. Authentication coverage scope

The scope is every file whose purpose is authentication, authorization or the login session (20 files with coverable code):

| Area | Files |
| --- | --- |
| Scheme setup, policies, development seed | `Extensions/AuthenticationExtensions.cs`, `Extensions/EntraIdAuthenticationExtensions.cs` |
| Login, refresh, logout endpoints | `Extensions/AuthEndpointExtensions.cs` |
| Authorization | `Authorization/*` (policies, both ownership handlers, `OwnerResolver`, `EntraPermissionMapper`) |
| Tokens and options | `Services/JwtOptions.cs`, `JwtLifetimeValidator.cs`, `UnvalidatedJwtReader.cs`, `TokenService.cs`, `PasswordHasher.cs`, `AuthenticationErrorOptions.cs`, `EntraIdOptions.cs`, `RefreshTokenService.cs` |
| Persistence and models | `Repositories/RefreshTokenRepository.cs`, `Repositories/UserRepository.cs`, `Models/User.cs`, `Models/RefreshToken.cs`, `Models/AuthDtos.cs` |

Not in scope, and why:

- **Migrations:** schema history, not authentication logic.
- **`SystemClock`:** shared infrastructure.
- **`ExceptionMiddleware`:** not authentication.
- **Quote and collection endpoints:** feature code. Their two authorization checks that were uncovered (`ownerId is null → 403` on create) were still analysed and are now tested (section 6).

Nothing is excluded from the CI measurement; the scope is only a filter for reporting. Widening it to the two endpoint files does not change the conclusion (both are at 99% or more after this piece).

## 3. Before and after coverage

Merged from the four projects' Cobertura reports with ReportGenerator 5.6.3 (the CI version), `-assemblyfilters:+QuotesApi`. Percentages are rounded down, as `check_coverage.py` prints them.

| Measure | Before | After |
| --- | --- | --- |
| Overall lines | 97.78% (2517/2574) | **98.36% (2532/2574)** |
| Overall branches | 93.61% (249/266) | **97.74% (260/266)** |
| **Auth lines** | **97.97% (676/690)** | **99.85% (689/690, truncated; 99.86% rounded)** |
| **Auth branches** | **93.60% (161/172)** | **100% (172/172)** |
| Auth methods fully covered | 106 of 111 | 110 of 111 |

Per file, before → after: the five files whose coverage changed, plus `RefreshTokenService.cs`, the only authentication file still below 100% of its lines. The other 14 authentication files were at 100% of their lines before and after. Five of those 14 (`AuthEndpointExtensions`, `TokenService`, `AuthDtos` and both repositories) have no measured branches (section 9), so for them the branch figure is "not measured", not 100%.

| File | Lines | Branches |
| --- | --- | --- |
| `AuthenticationExtensions.cs` | 91.07% → 100% (112/112) | 75.00% → 100% (24/24) |
| `EntraIdAuthenticationExtensions.cs` | 99.39% → 100% (165/165) | 95.45% → 100% (44/44) |
| `User.cs` | 92.86% → 100% (14/14) | 75.00% → 100% (4/4) |
| `EntraIdOptions.cs` | 100% (14/14) | 75.00% → 100% (4/4) |
| `UnvalidatedJwtReader.cs` | 95.24% → 100% (21/21) | 91.67% → 100% (12/12) |
| `RefreshTokenService.cs` | 98.86% (87/88), **unchanged**: line 74 is a compiler sequence point (section 5) | 100% (20/20), unchanged |

Actual auth-scope ReportGenerator summary (after):

```
Parser: MultiReport (4x Cobertura)
Classes: 23
Files: 20
Line coverage: 99.8%
Covered lines: 689
Uncovered lines: 1
Coverable lines: 690
Branch coverage: 100% (172 of 172)
Method coverage: 100% (111 of 111)
Full method coverage: 99% (110 of 111)
```

## 4. Test results (local, Release, Docker)

| Project | Before | After | New | Wall time (after) |
| --- | --- | --- | --- | --- |
| `Quotes.Tests.Unit` | 184 | **185** | 1 | 5 s |
| `Tests.Domain` | 26 | **29** | 3 | 5 s |
| `Quotes.Tests.Integration` (SQLite) | 305 | **325** | 20 | 24 s |
| `Quotes.Tests.SqlServer` (SQL Server 2022) | 17 | **17** | 0 | 49 s |
| **Total** | **532** | **556** | **24** | |

All passed, 0 failed, 0 skipped. `check_trx.py` agreed for all four reports (`total = executed = passed`). No existing test or assertion was removed or weakened; one existing theory gained a data row (`-1`), and one helper (`CountQuotesAsync`) gained an overload. Release build: 0 warnings, 0 errors. Testcontainers left 0 containers behind.

### 4.1 GitHub Actions verification

**[Run #27](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/48487798840), branch `day4-auth-coverage`, triggered by `pull_request` for [PR #16](https://github.com/thinkbridge-rnd/thinkschool-Kavin/pull/16): success**, as reported from the GitHub Actions run page.

| Job | Result |
| --- | --- |
| Build and test (.NET 10, Release) | **passed**, 1 min 21 s |
| SQL Server 2022 integration tests (Testcontainers) | **passed**, 1 min 26 s |
| Coverage gate (QuotesApi line coverage) | **passed**, 16 s |
| Total duration | 1 min 47 s |
| Artifacts | 4 |

What this proves, through the existing workflow's checks (Piece 1):

- the solution builds in Release on Linux;
- in all four test projects, every test executed and passed, none was skipped, and at least one test ran (`check_trx.py`);
- all four coverage reports were present, and the merged overall `QuotesApi` line coverage was at least 70% (coverage gate).

**Corrected in Attempt 2 (section 12):** the run's commit SHA is `15593ff330d112eddb9495902ba1089137ac6f10` (read from the run, no longer inferred), and the authentication-specific CI coverage was read from its artifacts: 689 of 690 lines and 172 of 172 branches, the same as the local figures. **Still not read from CI, so not claimed:** the per-project test counts and the exact overall percentage in the gate's job summary. The CI coverage gate itself measures overall `QuotesApi` line coverage only.

## 5. Uncovered code found, and the decision for each

| Location | What it does | Decision |
| --- | --- | --- |
| `AuthenticationExtensions.cs:166-184` (`SeedDevelopmentUserAsync`) | Creates the User Secrets user in Development only | **Tests added** (6 tests, 9 cases). The real risk is described in section 8 |
| `QuoteEndpointExtensions.cs:71`, `CollectionEndpointExtensions.cs:41` | `ownerId is null → 403` when creating | **Tests added**: an internal token signed with the API's key, holding `quotes.edit`, but whose `sub` is not a user ID |
| `EntraIdOptions.cs:44` (`EffectiveAudience`) | A configured `EntraId:Audience` replaces the client ID | **Test added** |
| `EntraIdAuthenticationExtensions.cs:47` | `ClockSkewSeconds` must be 0 to 300; only 600 was tested | **Theory row added** (`-1`) |
| `EntraIdAuthenticationExtensions.cs:62-63` | When Entra is disabled, the scheme is left unconfigured | **Test added**: invoking the scheme directly fails and no authority is set |
| `User.cs:19-20` | A user needs a password hash | **Test added** (domain) |
| `UnvalidatedJwtReader.cs:44-45` | An encrypted token (JWE) is never routed | **Contract test added**: it pins the observed rejection of an encrypted token; the guard is redundant for the verified version and token shape (sections 7 and 12.4) |
| `RefreshTokenService.cs:74` | Closing `}` of a `try` whose paths all return or throw | **Documented, no test**: a compiler sequence point in the async state machine, not reachable code |

No production code was removed: no uncovered line was dead code.

## 6. Regression tests added

**`Quotes.Tests.Integration/DevelopmentUserSeedTests.cs` (new, 9 cases).** Each test runs the real startup through `WebApplicationFactory` and switches the environment with `UseEnvironment`. The seed email and password are synthetic, generated per test, and given as in-memory settings. The factory removes User Secrets and environment variables, so a developer's real seed user can never reach these tests.

| Test | Proves |
| --- | --- |
| `Startup_InDevelopmentWithSeedUserConfigured_CreatesAUserWhoCanLogIn` | The seeded user logs in through `POST /api/auth/login` (200); the hash uses work factor 12 |
| `Startup_InDevelopmentWithSeedUserConfigured_LogsTheUserIdButNeverThePasswordOrHash` | The log names the user ID; no captured log line contains the password or the hash |
| `Startup_OutsideDevelopmentWithSeedUserConfigured_CreatesNoUser` (Production, Staging, Testing) | No user is created, the seed credentials get 401, and the seed writes no log at all |
| `Startup_SeedUserAlreadyExists_DoesNotCreateADuplicateOrChangeThePassword` | A restart with the same email (different case and padding) and a new password keeps one user and the original hash |
| `Startup_SeedPasswordLongerThan72Utf8Bytes_FailsWithoutCreatingAUser` | 25 × `€` (75 bytes) stops startup with a clear message that does not contain the password; no user is created |
| `Startup_SeedEmailWithoutPassword_CreatesNoUserAndLogsThatNoneIsConfigured` (null, empty) | No user is created; the informational log is written |

**Changed files (tests added; existing tests unchanged):**

| File | Added |
| --- | --- |
| `Quotes.Tests.Integration/AuthorizationPolicyTests.cs` | `CreateQuote_InternalTokenWhoseSubjectIsNotAUserId_Returns403AndSavesNothing` (4 cases: `not-a-user-id`, `0`, `-7`, `1.5`): 403, no `WWW-Authenticate`, no quote stored |
| `Quotes.Tests.Integration/CollectionAuthorizationTests.cs` | `CreateCollection_InternalTokenWhoseSubjectIsNotAUserId_Returns403AndSavesNothing` (4 cases), the same for collections |
| `Quotes.Tests.Integration/EntraAuthTests.cs` | `ConfiguredAudience_ReplacesTheClientId_AsTheOnlyAcceptedAudience`; `WhenDisabled_EntraSchemeInvokedDirectly_FailsClosedWithNoAuthority`; a `-1` row in `Startup_FailsWhenEnabledAndASettingIsMissingOrInvalid`. `CountQuotesAsync` gained a per-factory overload |
| `Tests.Domain/UserTests.cs` | `Constructor_MissingPasswordHash_ThrowsForThePasswordHash` (null, empty, whitespace), which checks the parameter name so the email check cannot satisfy it |
| `Quotes.Tests.Unit/Services/UnvalidatedJwtReaderTests.cs` | `TryReadIssuer_WellFormedEncryptedToken_ReturnsFalseAndNeverThrows` |

Why the disabled-scheme test is not a coverage test: with `EntraEnabled = false`, the factory still supplies every other Entra setting (tenant, client, allow-list) and trusts the test signing key. Only the `if (!entra.Enabled) return;` guard stops a correctly signed Entra token from authenticating if anything ever names the `EntraId` scheme directly. The mutation check (M6) confirms this.

## 7. Mutation verification

Each mutation changed one production line, rebuilt the test project, ran the targeted tests and was then reverted with `git checkout` by a script. Afterwards `git diff` on all production folders was empty.

| # | Mutation | Targeted tests | Result |
| --- | --- | --- | --- |
| M1 | Remove the `IsDevelopment()` guard (`if (false)`) | `DevelopmentUserSeedTests` | **Killed**: 4 of 9 failed (Production, Staging, Testing rows and the over-72-byte test). In Production the seeded login returned **200 OK** instead of 401 |
| M2a | Remove the `ownerId is null` check (quotes) | `CreateQuote_…NotAUserId` | **Killed**: 4 of 4; **500 Internal Server Error** instead of 403 |
| M2b | Remove the `ownerId is null` check (collections) | `CreateCollection_…NotAUserId` | **Killed**: 4 of 4 |
| M3 | `EffectiveAudience => ClientId` (ignore the configured audience) | `ConfiguredAudience_…` | **Killed** |
| M4 | Remove the password-hash guard in `User` | `Constructor_MissingPasswordHash_…` | **Killed**: 3 of 3, "no exception was thrown" |
| M5 | `ClockSkewSeconds is <= 300` (drop the lower bound) | `Startup_FailsWhenEnabled…` | **Killed**: the `-1` row, "No exception was thrown" |
| M6 | Remove `if (!entra.Enabled) return;` | `WhenDisabled_EntraSchemeInvokedDirectly_…` | **Killed**: `Assert.False(result.Succeeded)` failed: the token **authenticated** |
| M7 | Remove the `IsEncrypted` guard | `TryReadIssuer_WellFormedEncryptedToken_…` | **Survived, as predicted in Phase 1** |

**Why M7 survives.** With IdentityModel 8.19.2, a real JWE parses, but its `Issuer` is an empty string, because the payload is encrypted. The next check (`string.IsNullOrEmpty(value)`) already returns `false`. The guard is therefore **redundant under the current library behaviour**. It is kept because it states the intent explicitly and costs nothing (verified dependency version and conclusion: section 12.4). The new test pins the observed contract for the tested token (an encrypted token is not routed and `TryReadIssuer` does not throw). It does not prove that the guard is needed, because it also passes without it (M7 survives). It does not independently protect against a library that exposes an issuer replicated into the protected header, or against an exception from `Issuer`: the tested token carries `iss` only in its encrypted payload, and an exception would be caught by the method's `catch (Exception)`, which also returns `false` (section 12.4). The existing five-part row in `UnreadableTokens` is malformed and fails earlier, in the constructor, so before this piece no test reached this path with a real JWE.

Under M1 the over-72-byte test fails too: it checks the database through the factory's own `Testing` host, which then also runs the seed and fails to start. The five Development-environment cases still pass, as expected, because the mutation does not change Development behaviour.

## 8. Why the uncovered seed branch was surprising

Coverage said `SeedDevelopmentUserAsync` was only "partly covered": its first lines ran in five tests. That looked harmless, but it hid the real problem. The method ran only in Development hosts that had no seed user configured, and every non-Development host also had no seed user configured. So **deleting the `IsDevelopment()` guard would not have failed a single one of the 532 tests**, and a production deployment that inherited `SeedUser__Email` and `SeedUser__Password` would have quietly created a login with a known password. M1 confirms this: with the guard removed, the seeded login returned 200 OK in Production. The lesson is that a covered line is not a tested decision. The `if` was executed in both directions, but no test ever checked the one combination that matters: configured, but not in Development. Reading *why* code is uncovered, and asking "which test would fail if I deleted this?", found a real risk that the 97.97% figure hid.

## 9. Remaining limitations

- **`RefreshTokenService.cs:74`** stays uncovered: it is a compiler-generated sequence point (a closing brace after `return` and `catch` paths), not executable logic. All 20 branches of the service are covered.
- **Endpoint lambdas have no branch data.** Coverlet records no branches for the async state machines of minimal-API handlers, so `AuthEndpointExtensions` shows "0 of 0 branches". Its validation paths are verified by HTTP tests (for example `Login_MissingEmailOrPassword_Returns400`), but coverage cannot prove it.
- **Coverage cannot see validations that never fail.** `EntraIdAuthenticationExtensions.cs:35` ("Audience must not be blank") is reported as covered but can never fail on its own: a blank `Audience` falls back to `ClientId`, which line 30 already requires to be a GUID. It is redundant but harmless, and left unchanged.
- **The `IsEncrypted` guard is redundant** for IdentityModel 8.19.2 and the tested token shape, not shown to be strictly necessary (sections 7 and 12.4).
- **A whitespace-only seed password is accepted.** `SeedDevelopmentUserAsync` treats a null or empty `SeedUser:Password` as "not configured" (`IsNullOrEmpty`), but not `"   "`. That matches the rest of the API: passwords are opaque secrets that are never trimmed, so login (`AuthEndpointExtensions.cs`, `IsNullOrEmpty`) and `PasswordHasher` (`ThrowIfNullOrEmpty`) accept any non-empty password, including spaces. Only emails are trimmed. No Day 2 or Day 3 document states this rule explicitly; it is inferred from the code. There is no password-strength policy anywhere in the API, so a weak development password (whitespace or otherwise) is the developer's choice, limited to Development. It is left unchanged: rejecting whitespace only in the seed would make the seed stricter than login. A strength policy (for example a minimum length) would be a separate requirement, applied to every place a password is set.
- **CI test counts were not read.** GitHub Actions passed (section 4.1) and the authentication coverage was read from its artifacts (section 12.1), but the CI test counts were not. The test counts and mutation results in this document are local.
- **The global CI threshold stays at 70%.** The 80% auth requirement is checked with the auth-scope command in section 10, not enforced by CI.
- **Separate issue, not fixed here:** `dotnet` still reports `Microsoft.Bcl.Cryptography` 10.0.2 (High, GHSA-jhxf-6qff-p2jg), a transitive dependency of `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.15 that was already recorded in Piece 1. It needs its own change.

## 10. Verification commands

From the repository root, in Git Bash. Delete `TestResults/<project>` folders between runs (`collect_coverage.sh` requires exactly one report per project). `Quotes.Tests.SqlServer` needs Docker.

```bash
dotnet restore QuotesApi.slnx
dotnet build QuotesApi.slnx --configuration Release --no-restore
for name in Quotes.Tests.Unit Tests.Domain Quotes.Tests.Integration Quotes.Tests.SqlServer; do
  dotnet test "QuotesApi/$name/$name.csproj" --configuration Release --no-build \
    --logger "trx;LogFileName=$name.trx" --results-directory "TestResults/$name" \
    --collect:"XPlat Code Coverage" --blame-hang-timeout 10m --blame-hang-dump-type none
done
python .github/scripts/check_trx.py TestResults/*/*.trx
bash .github/scripts/collect_coverage.sh Quotes.Tests.Unit Tests.Domain Quotes.Tests.Integration Quotes.Tests.SqlServer

REPORTS="TestResults/coverage/Quotes.Tests.Unit.cobertura.xml;TestResults/coverage/Tests.Domain.cobertura.xml;TestResults/coverage/Quotes.Tests.Integration.cobertura.xml;TestResults/coverage/Quotes.Tests.SqlServer.cobertura.xml"

# Overall, exactly as the CI gate does it (70%).
reportgenerator "-reports:$REPORTS" -targetdir:TestResults/coverage-report \
  "-reporttypes:Cobertura;MarkdownSummaryGithub;TextSummary" -assemblyfilters:+QuotesApi
python .github/scripts/check_coverage.py TestResults/coverage-report/Cobertura.xml 70 QuotesApi

# Authentication scope only (80%): the same reports, filtered to the files in section 2.
AUTH="+**/Extensions/AuthenticationExtensions.cs;+**/Extensions/EntraIdAuthenticationExtensions.cs;+**/Extensions/AuthEndpointExtensions.cs;+**/Authorization/*.cs;+**/Services/JwtOptions.cs;+**/Services/JwtLifetimeValidator.cs;+**/Services/UnvalidatedJwtReader.cs;+**/Services/TokenService.cs;+**/Services/PasswordHasher.cs;+**/Services/AuthenticationErrorOptions.cs;+**/Services/EntraIdOptions.cs;+**/Services/RefreshTokenService.cs;+**/Repositories/RefreshTokenRepository.cs;+**/Repositories/UserRepository.cs;+**/Models/User.cs;+**/Models/RefreshToken.cs;+**/Models/AuthDtos.cs"
reportgenerator "-reports:$REPORTS" -targetdir:TestResults/auth-report \
  "-reporttypes:Cobertura;TextSummary" -assemblyfilters:+QuotesApi "-filefilters:$AUTH"
python .github/scripts/check_coverage.py TestResults/auth-report/Cobertura.xml 80 QuotesApi
```

Actual output of the two checks (after):

```
QuotesApi line coverage: 98.36% (2532 of 2574 lines); minimum 70%.
QuotesApi line coverage: 99.85% (689 of 690 lines); minimum 80%.
```

`reportgenerator` is `dotnet-reportgenerator-globaltool` 5.6.3, the version CI installs. `--blame-hang-timeout 10m` is the SQL Server job's value; CI uses 5 minutes for the other three projects.

## 11. Reflection

### What did you learn this session?

- A high percentage can hide a missing test of the decision that matters. The right question for each uncovered line is "what would break, and which test would notice?"
- Mutation checks turn "this test covers the line" into "this test fails when the behaviour breaks". They also expose redundant code (M7).
- Some uncovered code is not code at all (`RefreshTokenService.cs:74`), and some "covered" code can never fail (`:35`). Coverage measures execution, not assertion.
- Coverage tools have blind spots: no branch data for minimal-API async lambdas.

**Was any code hard to test, and why?** `SeedDevelopmentUserAsync` is an extension on `WebApplication` that reads `IConfiguration` directly and runs in the top-level `Program`, so only a full host can exercise it. `WebApplicationFactory` with `UseEnvironment` and in-memory settings makes that practical. Extracting a separate seeder service was considered and rejected as unnecessary. The disabled Entra scheme is unreachable over HTTP by design (the selector never routes to it), so its test calls `IAuthenticationService` directly.

**Why not 100%?** The one remaining line is a compiler artifact. A test written only to execute it is impossible, and would be artificial if it were possible.

### What would break this?

- Removing the `IsDevelopment()` guard, the null-owner checks, the configured-audience logic, the password-hash guard, the clock-skew lower bound or the disabled-Entra guard: each now fails a named test (section 7).
- Changing the factory to load real User Secrets or environment variables: the seed tests would depend on the machine (`ConfigurationIsolationTests` guards this).
- An IdentityModel upgrade that returns an issuer for an encrypted token: with the guard in place the encrypted-token test still passes (the guard returns first), so it does not detect this on its own; it would fail only if the guard were also removed (section 12.4).
- Raising the seed's BCrypt work factor: the creation test asserts `$12$` and fails on purpose.

## 12. Attempt 2: mentor feedback resolution

Documentation only. No production code, test, dependency or workflow changed. Mentor asked for three things; each is resolved below with evidence read on 2026-12-15 (CI figures from the GitHub Actions artifacts, not from local runs).

| Mentor finding | Status |
| --- | --- |
| 1. Remaining uncovered line: test or cleanup? | **Neither.** It is a compiler sequence point that no execution path can reach (12.3). Retained. |
| 2. Exact authentication coverage achieved in CI | **Verified from the CI artifacts** (12.1). Replaces the earlier "not read from CI" statements. |
| 3. Is the redundant guard necessary? | **Not established.** It is redundant for the verified version and token shape, and is retained for explicit encrypted-token rejection and defensive clarity (12.4). M7 is an equivalent mutant for that version and the tested contract. |

### 12.1 Authentication coverage in CI

Scope: the 20 authentication files listed in section 2 (also the `SCOPE` list in `evidence/auth_coverage.py`), measured over the four Cobertura reports of each run. Nothing is excluded from the CI measurement; the 20 files are only a reporting filter.

| | Original CI run | Latest successful CI run on `main` |
| --- | --- | --- |
| Run | [48487798840](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/48487798840) (`pull_request`, PR #16) | [49535424826](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/49535424826) (workflow `ci.yml`, success) |
| Commit (full SHA) | `15593ff330d112eddb9495902ba1089137ac6f10` (PR head, read from the run) | `01abec0fb37d7d07524dd8348fcd7d612ff39725` (merge of PR #44) |
| Artifacts used | `coverage-fast` (Unit, Domain, Integration), `coverage-sqlserver` | the same two names |
| Lines | **689 / 690** | **692 / 693** |
| Branches | **172 / 172** | **176 / 176** |
| Line coverage, rounded | 99.86% | 99.86% |
| Branch coverage | 100% | 100% |
| Uncovered authentication lines | `Services/RefreshTokenService.cs:74` only | `Services/RefreshTokenService.cs:74` only |
| Partially covered branches | none | none |

`main` has 3 more coverable lines and 4 more branches in the same 20 files than the original run; the uncovered line is the same.

**Rounding versus truncation.** 689/690 is 99.855%. Rounded to two decimals it is **99.86%**; truncated it is 99.85%. The earlier text (99.85%) was truncated, because `check_coverage.py` rounds down. ReportGenerator prints the same figure as `99.8%` (one decimal, truncated). Use 99.86% (rounded) or the counts; all are the same measurement. The 99.85% figures in sections 1, 3 and 10 are the truncated value of this local measurement.

**Preserved evidence** (the original artifacts expire on 2026-12-24):

| File | Content |
| --- | --- |
| [`evidence/auth_coverage.py`](evidence/auth_coverage.py) | Extraction script (Python standard library only) |
| [`evidence/auth-coverage-run-48487798840.json`](evidence/auth-coverage-run-48487798840.json), [`evidence/auth-coverage-run-49535424826.json`](evidence/auth-coverage-run-49535424826.json) | Sanitized summaries (counts and uncovered lines, no paths) |
| [`evidence/reportgenerator-summary-run-48487798840.txt`](evidence/reportgenerator-summary-run-48487798840.txt), [`evidence/reportgenerator-summary-run-49535424826.txt`](evidence/reportgenerator-summary-run-49535424826.txt) | ReportGenerator 5.6.3 text summaries |

Reproduce (while the artifacts exist): `gh run download <run> -n coverage-fast -D <dir>`, the same for `coverage-sqlserver`, then `python -I Day4/piece2/evidence/auth_coverage.py <dir> summary.json`. ReportGenerator cross-check: `reportgenerator -reports:"<dir>/**/*.cobertura.xml" -targetdir:<out> -reporttypes:TextSummary -assemblyfilters:+QuotesApi -filefilters:"+*/<each of the 20 files>"` (version 5.6.3, the CI version).

**Branch calculation, and its limits.** Taking the maximum covered branches per line is not the same as merging branch identities (two reports could each cover a different branch of one line). So the script merges by identity: a branch is keyed by file, line and Cobertura `condition number`, and is covered if any report covers it. Three matching calculation methods agree for both runs:

| Method | Run 48487798840 | Run 49535424826 |
| --- | --- | --- |
| Identity merge (file, line, condition number) | 172 / 172 | 176 / 176 |
| Maximum per line | 172 / 172 | 176 / 176 |
| ReportGenerator 5.6.3 merge | 172 / 172 | 176 / 176 |

Limitations:

- The identity merge assumes condition numbers (IL offsets) mean the same branch in every report. All reports of one run are built from the same source, and ReportGenerator, which does its own merge, gives the same result; this is not proven independently.
- A branch with a switch of several targets is weighted equally per condition; every condition in these reports is a two-way jump.
- The figures are authentication-scope only. The CI coverage gate itself checks overall `QuotesApi` line coverage (70%), not this scope.
- CI test counts were not read in this attempt and are still not claimed. The 556 tests in section 4 are local.
- ReportGenerator printed "file does not exist" warnings because the source files of the CI runner are not on this machine; they affect only source rendering, not the counts.

### 12.2 What the original run proves, corrected

Section 4.1 said the commit SHA of the run was inferred. It is now read from the run: the PR head is `15593ff330d112eddb9495902ba1089137ac6f10`. The run builds the pull-request merge of that commit with `main`, as `pull_request` runs do; the artifacts are from that merge.

### 12.3 The remaining uncovered line: `RefreshTokenService.cs:74`

Verified against the source and the coverage reports of both runs. Neither `RefreshTokenService.cs` nor `UnvalidatedJwtReader.cs` changed between `15593ff` and `01abec0`.

- **Statement:** the closing `}` of the outer `try` in `RotateAsync` (line 74, 8 spaces of indent). It is not code that does anything.
- **Why it is reported uncovered:** inside that `try`, every path returns or throws: `return await TryRotateAsync(...)` (line 63), the retry `return await TryRotateAsync(...)` inside `catch (DbUpdateConcurrencyException)` (line 72), or an exception that goes to `catch (FamilyRevocationConflictException)`. Execution never falls off the end of the `try`, so the compiler's sequence point for the closing brace in the async state machine is never reached. This follows from the source and from the report; the IL was not inspected.
- **Evidence that the real paths are covered** (hits across the reports of run 49535424826): first attempt, line 63: 28 hits; `catch (DbUpdateConcurrencyException)`, line 65: 4; `DiscardChanges()`, line 71: 4; the retry, line 72: 4; `catch (FamilyRevocationConflictException)`, line 75: 6. Tests: `ConcurrencyConflict_RechecksFreshStateAndRotatesWhenTheTokenIsStillActive` and `ConcurrencyConflict_WhenTheTokenWasReplacedMeanwhile_DetectsReuseAndRevokesTheFamily` (`RefreshTokenApiTests.cs`).
- **Realistic regression a test would catch:** a change to the retry or revocation logic. Those lines are covered and asserted. No behavior can regress on a brace.
- **Decision:** retain. An artificial test cannot execute the line. Restructuring `RotateAsync` only to remove a sequence point would change refresh-token rotation code, a security-sensitive path, for a cosmetic number.

### 12.4 Surviving mutation M7

- **Exact mutation:** remove the `IsEncrypted` guard in `UnvalidatedJwtReader.TryReadIssuer` (`if (jwt.IsEncrypted) return false;`, `UnvalidatedJwtReader.cs:44-45`).
- **Dependency evidence.** `dotnet list package --include-transitive` after a restore gives `Microsoft.IdentityModel.JsonWebTokens` **8.19.2** (the library that provides `JsonWebToken`) at both `15593ff` and `01abec0`; also `Microsoft.IdentityModel.Tokens`, `.Protocols.OpenIdConnect` and `System.IdentityModel.Tokens.Jwt` 8.19.2, with `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.15. The version did not change since the original assessment.
- **Observable behavior (verified by experiment on 2026-12-15, [summary](evidence/m7-experiment-summary.md)).** A probe in an isolated copy of `01abec0` built a real JWE with the same construction as the contract test. Under IdentityModel 8.19.2: `CanReadToken` true, `IsEncrypted` true, `Issuer` an empty string (not null), 0 claims. The mutant (`if (false)` instead of `if (jwt.IsEncrypted)`, one line, compiled: warning CS0162 "Unreachable code detected" at line 45 and a different `QuotesApi.dll` hash) passed the same 26 of 26 `UnvalidatedJwtReaderTests` as the baseline (26 of 26). So M7 survives, and removing the guard changes no observable result for this version and this token. The library's XML documentation does not describe `Issuer` for encrypted tokens and its source was not inspected; the behavior is established by this experiment, not by documentation.
- **Contract test:** `TryReadIssuer_WellFormedEncryptedToken_ReturnsFalseAndNeverThrows` (`UnvalidatedJwtReaderTests.cs`) builds a real JWE (AES256KW, A128CBC-HS256) whose issuer is only in the encrypted payload, asserts it is a readable and encrypted token, and asserts `TryReadIssuer` returns `false` with a null issuer. It verifies the observed rejection contract for that token. It passes with and without the guard, which is why M7 survives. It does not establish universal equivalence, and it does not independently prove protection against an issuer replicated into the protected header or against an exception from `Issuer`: such an exception would be caught by `catch (Exception)`, which also returns `false`, so the test could still pass without the guard.
- **Trust boundary.** `TryReadIssuer` reads the issuer without checking the signature and is used only by `SelectScheme` to choose a handler (`AuthenticationExtensions.cs:153-158`). It is not an authentication decision; only a token whose issuer equals the configured Entra issuer is routed to the Entra handler, and that handler then validates signature, issuer, audience and lifetime. Everything else goes to the internal handler. A token wrongly routed by a weaker reader would still be validated by a handler, not trusted. A search of the test projects found no test that sends a real JWE through the whole pipeline; the end-to-end test (`EntraAuthTests.cs:504`) uses a malformed five-part token, which fails earlier.
- **Conclusion:** M7 is an **equivalent mutant for the verified version (8.19.2) and the tested contract**. Strict necessity has **not been established**, and the evidence shows redundancy for this version and token shape. The guard is retained for explicit encrypted-token rejection and defensive clarity: it states "encrypted tokens are never routed" in the code, instead of depending on a library detail (an empty `Issuer`). Removing it would save one line and couple routing to that detail. Nothing was weakened to raise the mutation score, and the score stays 7 of 8.
- **Limits of the experiment:** one library version (8.19.2), one token shape (AES256KW, A128CBC-HS256, issuer only in the encrypted payload), the unit-level reader only. A JWE carrying `iss` in its protected header, and an exception from `Issuer`, were not tested; no end-to-end request was sent, and no other mutation was repeated. The guard is therefore described as equivalent for the verified version and tested contract, not universally. The source was restored (file hash identical before and after, `git status` clean, tests 26 of 26 again) and the scratch copy was removed.

### 12.5 Verification and limitations of this attempt

- Documentation and evidence only; `git diff` touches `Day4/` only. Production code, existing tests, dependencies and `.github/workflows` are unchanged.
- Run in this attempt: the focused `UnvalidatedJwtReaderTests` (26 tests) in a temporary copy, once as baseline, once against the M7 mutant and once after restoration (12.4). No full suite, no other mutation and no CI run. Other tools: `gh` (read-only: run, artifact, download), ReportGenerator 5.6.3, `dotnet restore` and `dotnet list package` (temporary locations) and the extraction script.
- The original run's artifacts expire on 2026-12-24. After that, only the preserved files above remain; the artifact download and the ReportGenerator command can no longer be repeated for that run.
- Coverage is measured on the commits above. It is not a claim about any later commit.

### 12.6 Coverage script limitations

`evidence/auth_coverage.py` is a small reporting helper, not a replacement for ReportGenerator. Its limits:

- **File matching:** a file is in scope only if its Cobertura `filename` equals one of the 20 relative paths exactly. It depends on the reports using paths relative to the `QuotesApi` project folder (true for these CI artifacts); a different source root would match nothing.
- **Missing-scope check:** `missing_scope_files` is computed across the combined reports. A file missing from one report but present in another is not flagged, and neither is a file missing from all but one project.
- **Branch identity:** a branch is keyed by file, line and condition number. If two classes in one file (for example a nested or compiler-generated class) share a line and a condition number, their branches could collide and be counted once.
- **Outcome counts:** the total branches of a line are divided equally among its conditions. That is exact for two-way jumps, which are all the conditions in these reports, but not for conditions with different numbers of outcomes (for example a switch).

These limits did not produce conflicting results for the two verified runs: the branch-identity calculation, the maximum-per-line calculation and ReportGenerator 5.6.3 all gave 172 of 172 and 176 of 176. That agreement does not prove the script for other inputs.

### 12.7 Independent review record (Copilot)

| Item | Record |
| --- | --- |
| Reviewer verdicts, as relayed | First review: **CHANGES REQUIRED** (0 Critical, 0 High, 1 Medium, 2 Low). Follow-up review: **APPROVED WITH LIMITATIONS**: all previous findings resolved, no new blocking findings |
| Medium: contract-test protection overstated | The test token has `iss` only in the encrypted payload, so the test cannot show behavior when `iss` is in the protected header; an exception from `Issuer` would be caught by `catch (Exception)` and return `false`, so the test may pass without the guard. **Correction:** sections 7, 9, 11, 12.4 and the section 5 table now say the test verifies the observed rejection contract for the tested token only, does not establish universal equivalence or protection against those two cases, and that strict necessity is not established. The guard is retained for explicit encrypted-token rejection and defensive clarity. |
| Low: coverage reporting inconsistent | Current figures are standardized (99.86% rounded for 689/690 and 692/693, branches 172/172 and 176/176); 99.85% appears only where labelled truncated or quoted as the output of `check_coverage.py` (section 10). `Day4/README.md` now cites the latest verified main run [49535424826](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/49535424826). |
| Low: coverage script limitations | Documented in 12.6. The script was not changed. |

Reviewer access limitations, as relayed: the shell sandbox could not start; the reviewer could not execute the coverage script, inspect the complete Git diff, rerun the M7 experiment or independently inspect the IdentityModel package; the local feedback branch was not yet available remotely. These limitations remain: the script, the M7 experiment and the package behavior were verified by the author, not independently re-executed by the reviewer.

The corrections were re-reviewed in the follow-up review (verdict above). The limitations above were not lifted by it.
