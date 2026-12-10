# Piece 2 - Authentication code at 80% coverage, with meaningful regression tests

## 1. Assessment requirements

- Reach at least **80% line coverage** for the authentication and authorization code built on Day 3.
- Measure with `dotnet test --collect:"XPlat Code Coverage"`; inspect every uncovered line and branch.
- For each gap: add a meaningful regression test, remove genuinely dead code (after approval), or document why it stays.
- No artificial tests, no excluding valid code, no weakening authentication or authorization, no real Azure calls, no real secrets, no change to the global 70% CI gate.

**Evidence status.** Test counts, coverage percentages and mutation results below are **local** (Windows, Docker Desktop, 2026-12-10). **GitHub Actions** passed all three CI jobs on [PR #16](https://github.com/thinkbridge-rnd/thinkschool-Kavin/pull/16) (section 4.1). The CI run proves that every job and the 70% overall coverage gate passed. Its exact coverage percentage and test counts were not read, so they are not claimed here.

| Item | Result |
| --- | --- |
| Authentication line coverage | **97.97% before, 99.85% after** (676 → 689 of 690 lines); requirement 80%: **met** (it was already met before this piece) |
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
| **Auth lines** | **97.97% (676/690)** | **99.85% (689/690)** |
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

**Not read from CI, so not claimed:** the exact overall percentage in the gate's job summary, the per-project test counts, and the commit SHA shown on the run page. The only commit pushed to this branch before PR #16 was opened is `15593ff`, so the run tested that commit (merged with `main`); this is inferred, not read from the run page. CI measures overall coverage only: the **authentication-specific figures (99.85% of lines, 172 of 172 branches) are local**, from the auth-scope command in section 10.

## 5. Uncovered code found, and the decision for each

| Location | What it does | Decision |
| --- | --- | --- |
| `AuthenticationExtensions.cs:166-184` (`SeedDevelopmentUserAsync`) | Creates the User Secrets user in Development only | **Tests added** (6 tests, 9 cases). The real risk is described in section 8 |
| `QuoteEndpointExtensions.cs:71`, `CollectionEndpointExtensions.cs:41` | `ownerId is null → 403` when creating | **Tests added**: an internal token signed with the API's key, holding `quotes.edit`, but whose `sub` is not a user ID |
| `EntraIdOptions.cs:44` (`EffectiveAudience`) | A configured `EntraId:Audience` replaces the client ID | **Test added** |
| `EntraIdAuthenticationExtensions.cs:47` | `ClockSkewSeconds` must be 0 to 300; only 600 was tested | **Theory row added** (`-1`) |
| `EntraIdAuthenticationExtensions.cs:62-63` | When Entra is disabled, the scheme is left unconfigured | **Test added**: invoking the scheme directly fails and no authority is set |
| `User.cs:19-20` | A user needs a password hash | **Test added** (domain) |
| `UnvalidatedJwtReader.cs:44-45` | An encrypted token (JWE) is never routed | **Contract test added**; the guard is redundant today (section 7) |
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

**Why M7 survives.** With IdentityModel 8.19.2, a real JWE parses, but its `Issuer` is an empty string, because the payload is encrypted. The next check (`string.IsNullOrEmpty(value)`) already returns `false`. The guard is therefore **redundant under the current library behaviour**. It is kept because it states the intent explicitly and costs nothing. The new test pins the method's contract (a real encrypted token is never routed and never throws). That would catch a future library version that exposed header claims or threw from `Issuer`, but it does not prove that the guard itself is needed. The existing five-part row in `UnreadableTokens` is malformed and fails earlier, in the constructor, so before this piece no test reached this path with a real JWE.

Under M1 the over-72-byte test fails too: it checks the database through the factory's own `Testing` host, which then also runs the seed and fails to start. The five Development-environment cases still pass, as expected, because the mutation does not change Development behaviour.

## 8. Why the uncovered seed branch was surprising

Coverage said `SeedDevelopmentUserAsync` was only "partly covered": its first lines ran in five tests. That looked harmless, but it hid the real problem. The method ran only in Development hosts that had no seed user configured, and every non-Development host also had no seed user configured. So **deleting the `IsDevelopment()` guard would not have failed a single one of the 532 tests**, and a production deployment that inherited `SeedUser__Email` and `SeedUser__Password` would have quietly created a login with a known password. M1 confirms this: with the guard removed, the seeded login returned 200 OK in Production. The lesson is that a covered line is not a tested decision. The `if` was executed in both directions, but no test ever checked the one combination that matters: configured, but not in Development. Reading *why* code is uncovered, and asking "which test would fail if I deleted this?", found a real risk that the 97.97% figure hid.

## 9. Remaining limitations

- **`RefreshTokenService.cs:74`** stays uncovered: it is a compiler-generated sequence point (a closing brace after `return` and `catch` paths), not executable logic. All 20 branches of the service are covered.
- **Endpoint lambdas have no branch data.** Coverlet records no branches for the async state machines of minimal-API handlers, so `AuthEndpointExtensions` shows "0 of 0 branches". Its validation paths are verified by HTTP tests (for example `Login_MissingEmailOrPassword_Returns400`), but coverage cannot prove it.
- **Coverage cannot see validations that never fail.** `EntraIdAuthenticationExtensions.cs:35` ("Audience must not be blank") is reported as covered but can never fail on its own: a blank `Audience` falls back to `ClientId`, which line 30 already requires to be a GUID. It is redundant but harmless, and left unchanged.
- **The `IsEncrypted` guard is redundant** with the current IdentityModel version (section 7).
- **A whitespace-only seed password is accepted.** `SeedDevelopmentUserAsync` treats a null or empty `SeedUser:Password` as "not configured" (`IsNullOrEmpty`), but not `"   "`. That matches the rest of the API: passwords are opaque secrets that are never trimmed, so login (`AuthEndpointExtensions.cs`, `IsNullOrEmpty`) and `PasswordHasher` (`ThrowIfNullOrEmpty`) accept any non-empty password, including spaces. Only emails are trimmed. No Day 2 or Day 3 document states this rule explicitly; it is inferred from the code. There is no password-strength policy anywhere in the API, so a weak development password (whitespace or otherwise) is the developer's choice, limited to Development. It is left unchanged: rejecting whitespace only in the seed would make the seed stricter than login. A strength policy (for example a minimum length) would be a separate requirement, applied to every place a password is set.
- **CI evidence is pass/fail only.** GitHub Actions passed (section 4.1), but its exact coverage percentage and test counts were not read. The test counts, coverage figures and mutation results in this document are local.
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
- An IdentityModel upgrade that reads claims from a JWE header: the encrypted-token contract test fails.
- Raising the seed's BCrypt work factor: the creation test asserts `$12$` and fails on purpose.
