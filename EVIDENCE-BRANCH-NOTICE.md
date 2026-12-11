# Evidence branch: do not merge

This branch (`day5-experiment-n-plus-1`) exists only so the Day 5 Piece 1 commits can be read on GitHub.

- `f0b46ed` intentionally introduces an N+1 query into `QuoteRepository.GetAllAsync`. It is a deliberate performance regression used to capture a before-fix trace on a local database. It was never in `main` and must never reach it. Its message says "local only"; it was pushed afterwards, as evidence.
- `c934416` adds the database command-count regression test. It fails against `f0b46ed`.
- `c9f4828` is the fix: one ordered, paged, soft-delete-filtered query.

The reviewable work is the pull request branch `day5-observability-diagnosis`, which has no experiment commit. Its write-up is in `Day5/piece1/README.md`.
