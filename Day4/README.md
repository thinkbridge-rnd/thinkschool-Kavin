# Day 4 - Thinkschool Assessments

| Piece | Topic | Status |
| --- | --- | --- |
| [Piece 1](piece1/README.md) | CI pipeline with code coverage and a 70% coverage gate | **Verified.** GitHub CI passed on push ([run 48464645682](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/48464645682), 97.7% line coverage) and on [PR #15](https://github.com/thinkbridge-rnd/thinkschool-Kavin/pull/15) ([run 48473550100](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/48473550100)). Branch protection on `main` is active with all three checks required. Local with Docker: 532 tests passed, 97.7% line and 93.6% branch coverage. Unconfirmed: CI SQL Server test count, PR run's exact coverage |
| [Piece 2](piece2/README.md) | Authentication code at 80% coverage, with meaningful regression tests | **Verified locally** (CI pending). Authentication line coverage 97.97% → 99.85% (689 of 690), branches 93.60% → 100% (172 of 172); requirement 80%. 24 new test cases, 556 passed, 0 failed, 0 skipped with Docker. Overall 98.36% (70% gate unchanged). Production code unchanged; 7 of 8 mutations detected, the survivor a documented redundant guard |
