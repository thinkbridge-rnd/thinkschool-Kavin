# Independent review corrections — evidence summary

Distinguishes automated tests, fixture (visual only) and real-integration results. Nothing here is a manual check by the reviewer.

| Item | Evidence |
|---|---|
| Original code (pre-fix) | `before/` (component, template, CSS, spec, angular.json) |
| Regression tests, failing on original code | `regression-FAILING-output.txt` — 9 failed / 22 passed (31). `regression-attempt1-harness-cascade-output.txt` is an earlier run that cascaded because my own loading test asserted before flushing its HTTP request; kept unedited, fixed in the test only. |
| Corrected implementation | `../../AGENT-OUTPUT-REVISED.md` (original untouched in `../../AGENT-OUTPUT.md`) |
| Regression tests, passing | `regression-PASSING-output.txt`, `final-test-output.txt` — 34 of 34 |
| Before/after diff | `before-after.diff` |
| Production build | `final-build-output.txt` — no warnings |
| Real API (disposable DB, authenticated POST, 7 quotes) | `real-api-response.txt`, `real-api-seeded-*.png`, `real-api-backend-down-desktop.png`, script `seed-real-api.ps1` |
| Pre-fix screenshots (fixture/empty, old hint) | `before/screenshots-pre-fix/` |

## Notes
- The "20 quotes" hint test passes on the original code only because `pageSize` happens to equal 20. That coincidence is why the bug survived.
- Screenshots use headless Edge with `--force-prefers-reduced-motion`; normal-motion animation was not visually verified.
- Through the Angular dev proxy, a stopped backend arrives as a 5xx, so the UI shows the "ran into a problem" message. The status-0 "Can't reach" message is covered by an automated test only.
- Evidence text had the local user path replaced with `<repo>`; results are unchanged.
