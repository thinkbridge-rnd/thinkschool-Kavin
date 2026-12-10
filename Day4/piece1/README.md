# Piece 1 - CI pipeline with code coverage and a 70% coverage gate

## 1. Assessment objective

Extend the existing Day 3 CI pipeline (not replace it) so that every change is built, tested and measured:

- run CI on pushes to any branch and on pull requests into `main`;
- collect code coverage from all four test projects with Coverlet;
- upload the test (TRX) and coverage (Cobertura) reports, also when tests fail;
- merge the reports and fail CI when combined production line coverage is below **70%**;
- make sure test failures, missing reports and a failed coverage check can never produce a successful required status check;
- keep the existing pinned actions, read-only permissions, concurrency, timeouts, SQL Server Testcontainers job and TRX validation;
- do not exclude valid production code to raise the number.

**Evidence status.** Section 9 is **local** evidence: first without Docker (three projects), then with Docker Desktop (all four projects, section 9.1). Section 10 is **GitHub Actions** evidence.

| Item | Status |
| --- | --- |
| GitHub Actions runs of this workflow | **passed**: all three jobs in both the push run ([48464645682](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/48464645682)) and the PR run ([48473550100](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/48473550100)) (section 10) |
| `Quotes.Tests.SqlServer` with coverage (real SQL Server 2022) | **passed in CI** (both runs); **17 passed, 0 failed, 0 skipped locally** with Docker (section 9.1). The CI test count is **unconfirmed** (CI logs not read yet) |
| Complete four-project coverage percentage | **97.7%** in the push run and **97.7%** locally (both 2517 of 2574 lines, section 9.1); the earlier local three-project figure was 87.95%. The PR run's percentage is **unconfirmed** (its gate passed, so it is at least 70%) |
| `push` trigger (any branch) | **verified**: run 48464645682 was push-triggered (section 10) |
| `pull_request` trigger into `main` | **verified**: run 48473550100 was triggered by [PR #15](https://github.com/thinkbridge-rnd/thinkschool-Kavin/pull/15) (section 10) |
| Branch protection on `main` | **verified**: ruleset "Main Branch Protection", Active, all three CI checks required (section 8) |

## 2. Implementation summary

| Area | Change |
| --- | --- |
| Triggers | `push` on any branch (`"**"`) and `pull_request` into `main` (was: `main`, `day3`, `day3-*`) |
| Coverage collection | `coverlet.collector` 8.0.1 in the four test projects; `--collect:"XPlat Code Coverage"` on both `dotnet test` commands |
| Report naming | Each project writes to its own `TestResults/<project>` folder, so its report is known by name. TRX names are unchanged (`<project>.trx`) |
| Artifacts | Two new coverage artifacts (`coverage-fast`, `coverage-sqlserver`), uploaded with `if: always()`, next to the existing TRX artifacts |
| Coverage gate | New `coverage-gate` job: requires both test jobs to succeed and all four reports to exist, merges them with ReportGenerator 5.6.3 and fails below 70% |
| Production code and tests | **Unchanged** |

Package versions were checked on nuget.org on 2026-12-10:

- `coverlet.collector` **8.0.1** (MIT). The newest is 10.1.1, but Coverlet's documentation for 10.x requires `Microsoft.NET.Test.Sdk` 18.4.0 or later. This repository pins 18.0.1, and 8.x documents a minimum of 17.13.0. Staying on 8.x avoids an unrelated Test SDK upgrade.
- `dotnet-reportgenerator-globaltool` **5.6.3** (Apache-2.0), released 2026-12-05. It ships a `net10.0` build.
- `actions/download-artifact` **v8.0.2**, pinned to commit `9000827ccba6bdab643e8b6fd33ac0654aef8333`. Its README pairs it with `upload-artifact@v7`, which this repository already uses.

## 3. CI pipeline architecture

```
push (any branch) / pull_request (main)
        |
        +--> build-and-test --------------------+   restore, Release build, project-list check,
        |      unit, domain, SQLite integration |   tests + coverage, check_trx.py,
        |      artifacts: test-results,         |   collect_coverage.sh
        |                 coverage-fast         |
        |                                       v
        +--> sqlserver-integration --------> coverage-gate (needs both, if: always())
               Docker check, image pull,         1. both test jobs succeeded?
               tests + coverage, check_trx.py,   2. all four named reports present?
               collect_coverage.sh               3. ReportGenerator merge (+QuotesApi only)
               artifacts: sqlserver-test-results,4. check_coverage.py >= 70%
                          coverage-sqlserver
```

The two test jobs still run in parallel, as on Day 3. The gate starts when both have finished, whatever their result.

## 4. Changed files and their responsibilities

| File | Responsibility |
| --- | --- |
| [`.github/workflows/ci.yml`](../../.github/workflows/ci.yml) | Triggers, coverage collection in both test jobs, artifact uploads, the `coverage-gate` job |
| [`.github/scripts/collect_coverage.sh`](../../.github/scripts/collect_coverage.sh) | New. Copies exactly one Cobertura report per project to `TestResults/coverage/<project>.cobertura.xml`; fails on 0 or more than 1 |
| [`.github/scripts/check_coverage.py`](../../.github/scripts/check_coverage.py) | New. Validates the merged report and enforces the minimum line coverage |
| [`.github/scripts/check_trx.py`](../../.github/scripts/check_trx.py) | **Unchanged** (no defect found); only its report paths in `ci.yml` moved to `TestResults/<project>/<project>.trx` |
| `QuotesApi/Quotes.Tests.Unit/Quotes.Tests.Unit.csproj`, `QuotesApi/Tests.Domain/Tests.Domain.csproj`, `QuotesApi/Quotes.Tests.Integration/Quotes.Tests.Integration.csproj`, `QuotesApi/Quotes.Tests.SqlServer/Quotes.Tests.SqlServer.csproj` | One `coverlet.collector` 8.0.1 reference each (`PrivateAssets="all"`), with a comment on why it stays on 8.x |

## 5. Coverlet and ReportGenerator

**Coverlet** (`coverlet.collector`) is a VSTest data collector. When `dotnet test` runs with `--collect:"XPlat Code Coverage"`, it instruments the assemblies under test (here `QuotesApi.dll`), records which lines and branches the tests executed and writes `coverage.cobertura.xml`. Test assemblies are not instrumented by default, so each report contains only the `QuotesApi` assembly. This was checked on all three local reports.

It works here because the test projects run in **VSTest mode**: xUnit v3 with `xunit.runner.visualstudio` and `Microsoft.NET.Test.Sdk`, and no `global.json` that switches to Microsoft Testing Platform. Coverlet's documentation states that `coverlet.collector` does not work with Microsoft Testing Platform.

Two details shaped the workflow:

- **The report is written twice.** Coverlet writes `TestResults/<project>/<guid>/coverage.cobertura.xml`. The TRX logger keeps a second copy as a test attachment under `<user>_<machine>_<time>/In/<machine>/`. `collect_coverage.sh` matches only the first level (`TestResults/<project>/*/coverage.cobertura.xml`), so it takes exactly one.
- **Report names must survive the artifact round trip.** `upload-artifact` stores paths relative to the matched files' common folder, so the single SQL Server report would lose its folder name. Copying each report to `TestResults/coverage/<project>.cobertura.xml` gives every file a unique, meaningful name.

**ReportGenerator** merges the four reports into one Cobertura file (`-reporttypes:Cobertura;MarkdownSummaryGithub`). It merges **per source line**, so a line covered by several test projects counts once. `-assemblyfilters:+QuotesApi` keeps only the production assembly. The Markdown summary is added to the job summary on GitHub. ReportGenerator 5.6.3 has no built-in threshold option (checked with `reportgenerator -h`), so the threshold is a separate script.

## 6. The 70% coverage gate

The threshold is a workflow variable, `MIN_LINE_COVERAGE: "70"`. The `coverage-gate` job enforces it in four steps.

1. **Both test jobs must have succeeded.** The job runs with `if: ${{ always() }}`, and its first step fails unless `needs.build-and-test.result` and `needs.sqlserver-integration.result` are both `success`.
   - Why not the default condition: with the default `success()`, a failed test job would make the gate **skipped**. GitHub treats a skipped job as passing for a required status check.
   - `always()` also runs the gate when a run is cancelled, so a cancelled run fails instead of passing.
2. **All four reports must exist.** The expected names come from the existing `FAST_TEST_PROJECTS` and `SQLSERVER_TEST_PROJECT` variables, which `build-and-test` already checks against `QuotesApi.slnx`. A missing or empty report fails the step. Only these named files are passed to ReportGenerator: nothing else is merged, and nothing missing is silently ignored.
3. **Merge** with ReportGenerator 5.6.3, installed at that exact version.
4. **Check** with `check_coverage.py`, which rejects the report when:
   - it is missing, is not valid XML, or has a root element other than `<coverage>`;
   - `lines-covered` or `lines-valid` is missing, negative or not an integer;
   - it contains any assembly other than `QuotesApi`, or no assembly;
   - it has no coverable `QuotesApi` lines;
   - its totals do not equal the counts recomputed from the distinct `(file, line)` entries. This catches inconsistent counters and double counting;
   - the minimum is not a number from 0 to 100.

   The comparison is exact integer arithmetic (`covered * 100 >= minimum * valid`), so floating-point rounding cannot turn 69.99% into a pass. The printed percentage is rounded **down**, so the message never shows more coverage than was measured.

Nothing is excluded from coverage. Migrations, `Program` and the SQL Server context are all measured.

## 7. Local verification (Windows, no Docker)

Commands, from the repository root; the same as CI's `build-and-test`. Run in Git Bash:

```bash
dotnet restore QuotesApi.slnx
dotnet build QuotesApi.slnx --configuration Release --no-restore
for name in Quotes.Tests.Unit Tests.Domain Quotes.Tests.Integration; do
  dotnet test "QuotesApi/$name/$name.csproj" --configuration Release --no-build \
    --logger "trx;LogFileName=$name.trx" --results-directory "TestResults/$name" \
    --collect:"XPlat Code Coverage" --blame-hang-timeout 5m --blame-hang-dump-type none
done
python .github/scripts/check_trx.py TestResults/Quotes.Tests.Unit/Quotes.Tests.Unit.trx \
  TestResults/Tests.Domain/Tests.Domain.trx \
  TestResults/Quotes.Tests.Integration/Quotes.Tests.Integration.trx
bash .github/scripts/collect_coverage.sh Quotes.Tests.Unit Tests.Domain Quotes.Tests.Integration
reportgenerator "-reports:TestResults/coverage/Quotes.Tests.Unit.cobertura.xml;TestResults/coverage/Tests.Domain.cobertura.xml;TestResults/coverage/Quotes.Tests.Integration.cobertura.xml" \
  -targetdir:TestResults/coverage-report "-reporttypes:Cobertura;MarkdownSummaryGithub" -assemblyfilters:+QuotesApi
python .github/scripts/check_coverage.py TestResults/coverage-report/Cobertura.xml 70 QuotesApi
```

`collect_coverage.sh` expects a fresh `TestResults/<project>` folder. A second local run finds two reports and fails, by design. Delete those folders between runs.

## 8. Branch protection

**Configured and verified** (ruleset creation confirmed by Kavin's screenshot):

| Setting | Value |
| --- | --- |
| Ruleset name | Main Branch Protection |
| Enforcement status | Active |
| Target branch | `main` |
| Required status checks | all three CI checks, with GitHub Actions as the source |

The confirmed evidence covers the items in this table only. The other recommended settings below (pull request required, up-to-date branches, blocked force pushes and deletions) are recorded as recommendations, not as verified configuration.

The setup steps, after the workflow has run once on GitHub (check names only appear after a run):

1. **Settings → Rules → Rulesets → New branch ruleset.** Target: the default branch (`main`); enforcement status **Active**.
2. Enable **Require a pull request before merging**.
3. Enable **Require status checks to pass** and **Require branches to be up to date before merging**. Add:
   - `Coverage gate (QuotesApi line coverage)`
   - `Build and test (.NET 10, Release)`
   - `SQL Server 2022 integration tests (Testcontainers)`

   The gate alone is sufficient, because it fails whenever a test job did not succeed. Requiring all three shows directly which part failed.
4. Enable **Block force pushes** and **Restrict deletions**.

## 9. Verification results (local, 2026-12-10)

| Check | Result |
| --- | --- |
| Restore | succeeded |
| Release build, whole solution | **0 warnings, 0 errors** (10.61 s) |
| `Quotes.Tests.Unit` | **184 passed**, 0 failed, 0 skipped (7 s wall) |
| `Tests.Domain` | **26 passed**, 0 failed, 0 skipped (8 s wall) |
| `Quotes.Tests.Integration` (SQLite) | **305 passed**, 0 failed, 0 skipped (24 s wall) |
| Total Docker-free | **515 passed** (the same counts as Day 3 piece 7; no test added or removed) |
| `Quotes.Tests.SqlServer` | **pending**: not run locally (no Docker); runs in CI only. Later run locally with Docker: 17 passed (section 9.1) |
| `check_trx.py` on the three reports | passed |
| `collect_coverage.sh` | one report per project collected; TRX attachment copies ignored |
| **Local line coverage, three projects** | **87.95% (2264 of 2574 lines)**, `QuotesApi` only, nothing excluded. ReportGenerator shows it rounded to 87.9%; the exact value is 87.9565% |
| Gate "Check coverage reports" step, run verbatim from `ci.yml` | **failed as expected**: `Missing coverage report: TestResults/coverage/Quotes.Tests.SqlServer.cobertura.xml` |
| Gate "Check test jobs succeeded" step, all 16 combinations of `success`, `failure`, `cancelled` and `skipped` | only `success` + `success` passes |
| `check_coverage.py` on the real merged report | passes at 70, 87.95 and 0; fails at 87.96, 88 and 100 |
| Same report merged twice | identical totals (2221 of 2574), so overlapping lines are not double-counted |
| `git diff --check` | clean |

**Coverage validation: 22 of 22 cases behaved as expected** (synthetic Cobertura files, minimum 70 unless stated):

| Expected result | Cases |
| --- | --- |
| Pass (3) | exactly 70.00% (7 of 10); 70.10% (701 of 1000); duplicate line entries counted once |
| Fail (19) | 69.90% (699 of 1000); missing file; malformed XML; wrong root element; missing counter; negative counter; non-integer counter; covered > valid; totals inconsistent with line entries; negative hits; zero coverable lines; test assembly only; extra assembly; minimum `abc`, `NaN`, `Infinity`, `-1`, `101`; no arguments |

`collect_coverage.sh` edge cases: no report (0), two stale reports (2), a project that never ran, and no arguments all fail. A single report passes.

**Workflow checks (local, structural).** The YAML parses. Every `uses:` is pinned to a full commit SHA. Every `steps.<id>` and `needs.<job>` reference resolves. All 18 `run:` blocks pass `bash -n`. The four uploads use `if: always()`. The download pattern `coverage-*` matches exactly `coverage-fast` and `coverage-sqlserver`. The committed scripts are LF (the index normalises them), as the Ubuntu runners need. `actionlint` was **not** run: it is not installed on this machine.

### 9.1 Local verification with Docker, all four projects (2026-12-10)

Docker Desktop 4.102.0 with WSL 2 was installed after the first local run: Docker Engine 29.10.1, Linux containers on amd64. The SQL Server tests used the existing Testcontainers fixture unchanged. No container was started by hand. The pinned image was pulled first, as in CI, after checking that it equals `SqlServerContainerFixture.Image` (220 s).

The commands were the same as in section 7, plus `Quotes.Tests.SqlServer` with `--blame-hang-timeout 10m`, as in CI. Each run started from fresh `TestResults/<project>` folders after a Release build (**0 warnings, 0 errors**, 12.06 s).

| Project | Passed | Failed | Skipped | Total | Wall time |
| --- | --- | --- | --- | --- | --- |
| `Quotes.Tests.Unit` | 184 | 0 | 0 | 184 | 6 s |
| `Tests.Domain` | 26 | 0 | 0 | 26 | 6 s |
| `Quotes.Tests.Integration` (SQLite) | 305 | 0 | 0 | 305 | 23 s |
| `Quotes.Tests.SqlServer` (SQL Server 2022) | 17 | 0 | 0 | 17 | 56 s (29 s test run) |
| **Total** | **532** | **0** | **0** | **532** | |

The `check_trx.py` counters agree for all four reports (`total = executed = passed`). `collect_coverage.sh` found exactly one report per project, and the gate's "Check coverage reports" step found all four.

**Coverage, four projects merged locally (ReportGenerator 5.6.3, `+QuotesApi`), compared with CI:**

| Item | Local, four projects | GitHub CI (section 10) |
| --- | --- | --- |
| Parser | MultiReport (4x Cobertura) | MultiReport (4x Cobertura) |
| Assemblies / classes / files | 1 / 56 / 56 | 1 / 56 / 56 |
| **Line coverage** | **97.7% (2517 of 2574)**; exact 97.78% | **97.7% (2517 of 2574)** |
| Uncovered lines | 57 | 57 |
| **Branch coverage** | **93.6% (249 of 266)** | **93.6% (249 of 266)** |
| `check_coverage.py` at 70% | passed: "97.78% (2517 of 2574 lines)" | passed |

The local and CI results are identical, on Windows and on Ubuntu. Where the 57 uncovered lines are, by method in the merged report:

- 29 in the `Down` methods of the six migrations. Rollback never runs, because startup only migrates up.
- 10 in `AuthenticationExtensions.SeedDevelopmentUserAsync`.
- 9 in `CollectionRepository` (`DeleteAsync` 8, `UpdateAsync` 1).
- 9 lines spread over eight other methods, including `SystemClock.UtcNow`. No tests were added or changed to raise coverage.

The gate's threshold boundary on this report: it passes at 70% and at 97.78%, and fails at 97.79% and at 100%.

**Testcontainers cleanup.** Before the run there were no containers and no volumes, and only the three default networks. During the SQL Server tests, Docker showed exactly one `mssql/server:2022-CU27-GDR2-ubuntu-22.04` container plus the Testcontainers `ryuk` reaper. Afterwards there were **0 containers** (running or stopped), **0 volumes**, the same three default networks, and **0 resources with the `org.testcontainers` label**. Only the cached images remain: SQL Server 2.2 GB and `ryuk` 4.83 MB.

## 10. CI verification

**GitHub Actions run [48464645682](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/48464645682), as reported from GitHub Actions: all three jobs passed.** The run was **push-triggered**, as shown on the run page (screenshot checked by Kavin).

| Job | Result |
| --- | --- |
| Build and test (.NET 10, Release) | **passed**, 1 min 14 s |
| SQL Server 2022 integration tests (Testcontainers) | **passed**, 1 min 23 s |
| Coverage gate (QuotesApi line coverage) | **passed**, 32 s |

Coverage gate summary (ReportGenerator, from the gate's job summary):

| Item | CI (four projects) | Local (three projects, section 9) |
| --- | --- | --- |
| Parser | MultiReport (4x Cobertura) | MultiReport (3x Cobertura) |
| Assemblies / classes / files | 1 / 56 / 56 | 1 / 56 / 56 |
| **Line coverage** | **97.7%** | **87.95%** (ReportGenerator: 87.9%) |
| Covered lines | 2517 | 2264 |
| Uncovered lines | 57 | 310 |
| Coverable lines | 2574 | 2574 |
| Branch coverage | 93.6% (249 of 266) | 93.6% (249 of 266) |
| Required minimum line coverage | 70% | 70% |

Reading the numbers:

- **4x Cobertura** confirms that all four reports reached the gate and were merged.
- The coverable lines are the same on both sides (2574), so the CI build measured the same production code. The 253 extra covered lines (2517 − 2264) come from the SQL Server job, which is the only report the local run lacks. For example, the SQL Server migration (`InitialSqlServer`) was at 0% locally and only runs in that job. The per-class CI breakdown was not reviewed.
- 2517 / 2574 = 97.79%. ReportGenerator truncates to one decimal (97.7%), as it showed 87.956% as 87.9% locally.
- Branch coverage did not change: the SQL Server tests covered new lines but no additional branches.

**Pull-request-triggered run [48473550100](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/48473550100), for [PR #15](https://github.com/thinkbridge-rnd/thinkschool-Kavin/pull/15), as reported from GitHub Actions: all three jobs passed.**

| Job | Result |
| --- | --- |
| Build and test (.NET 10, Release) | **passed**, 1 min 31 s |
| SQL Server 2022 integration tests (Testcontainers) | **passed**, 1 min 14 s |
| Coverage gate (QuotesApi line coverage) | **passed**, 21 s |
| Total duration | 1 min 58 s |
| Artifacts | 4 (expected: `test-results`, `sqlserver-test-results`, `coverage-fast`, `coverage-sqlserver`; names not checked) |

This verifies the `pull_request` trigger. The gate passing means all four coverage reports were present and line coverage was at least 70%. **The exact percentage of this run was not read** from its job summary.

**Unconfirmed, until the CI logs are checked:**

- **The CI `Quotes.Tests.SqlServer` test count** (both runs). The job passing means `check_trx.py` found at least one test, every test executed and passed, and none were skipped. It does not give the count. Locally the count is 17 (section 9.1).
- **The PR run's exact coverage percentage.**

## 11. What did I learn?

- GitHub treats a **skipped** job as passing for a required status check. A gate that depends on other jobs must run with `always()` and check their results itself.
- `dotnet test` with the TRX logger stores a second copy of each coverage report. "Find the report" needs an exact location, not a recursive search.
- `upload-artifact` drops the common parent folder, so names must be unique in the file name itself.
- Coverage totals in a report are claims; recomputing them from the line entries turns them into evidence.
- Comparing percentages with integers avoids rounding at the threshold; display rounding must never round up.
- A package's newest version is not automatically compatible: coverlet 10.x would have forced a Test SDK upgrade.

## 12. What would break this?

- Upgrading `coverlet.collector` to 10.x without upgrading `Microsoft.NET.Test.Sdk` to 18.4.0 or later (Coverlet's documented minimum).
- Switching the test projects to Microsoft Testing Platform (a `global.json` `test.runner` setting): `coverlet.collector` collects nothing, and the gate fails on missing reports.
- Changing the gate's `if: always()` back to the default: a failed test job would leave the required check skipped, which GitHub counts as passing.
- Removing `--results-directory TestResults/<project>`: the reports can no longer be told apart, and `collect_coverage.sh` fails.
- Re-running locally without deleting `TestResults/<project>`: two reports are found, so collection fails (by design).
- Adding a fifth test project: the existing slnx check fails until it is added to a job's list. The gate then requires its report automatically.
- Renaming the `QuotesApi` assembly: the assembly filter and `check_coverage.py` find no production code and fail.
- Coverage dropping below 70%, for example by adding untested production code: the gate fails, as intended.
- ReportGenerator 5.6.3 being unlisted from nuget.org: the install step fails loudly.

## 13. Known limitations

- **Unconfirmed:** the CI `Quotes.Tests.SqlServer` test count (17 locally, section 9.1) and the PR run's exact coverage percentage (section 10). The push and PR runs both passed, and branch protection is active (sections 8 and 10).
- Branch protection is verified for the ruleset name, enforcement, target and the three required checks only (section 8).
- The first local coverage figure (87.95%) covers three of four projects. With Docker, the local four-project figure (97.7%, section 9.1) equals CI.
- The CI results in section 10 are as reported from the GitHub Actions run page. I have not opened the run's artifacts here (no GitHub CLI on this machine).
- A commit pushed to a branch with an open PR into `main` runs CI twice (once for `push`, once for `pull_request`).
- A cancelled run's gate starts and fails. This is intentional, but it shows a red job on superseded runs.
- Line coverage only; branch coverage (93.6% locally) is reported in the job summary but not enforced.
- `QuotesApi.Services.SystemClock` (the production `IClock`) has 0% coverage, because the tests use a fake clock by design. Not excluded.
- `dotnet list package --vulnerable` now reports `Microsoft.Bcl.Cryptography` 10.0.2 (High, GHSA-jhxf-6qff-p2jg). It comes in transitively through `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.15 in the production project. It is present on `main` and not introduced here (Day 3 piece 7 recorded no vulnerable packages on 2026-12-09). It is to be assessed and fixed separately.
- The ReportGenerator tool is downloaded from nuget.org on every gate run (pinned version, no lock hash).
