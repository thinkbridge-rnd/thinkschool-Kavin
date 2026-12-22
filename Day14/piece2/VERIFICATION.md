# VERIFICATION (Day 14 Piece 2, after independent review)

Labels: **mocked** = API faked (network layer or `HttpTestingController`); **real** = unmodified API, throwaway instance
(temp SQLite, random key and account, port 5733, stopped after the initial run); **reused** = not re-run, earlier result.
Servers on 4312 and 5199 were not touched; the dev server used 4733 and was stopped afterwards.

## Final run, after the correction (local)

| Command | Result | Kind |
|---|---|---|
| `npx ng test --watch=false` (once) | 8 files, **293 passed**, 0 failed (9.5 s) | mocked, jsdom |
| `npx ng build` | success, no warnings, no budget change; initial 306.63 kB raw / 77.55 kB transfer | local |
| `node e2e/signal-forms-review.mjs` | **52 of 52** (A reset 6, B state 11, C switching 24, D server 10, E mobile 1) | mocked network, real Chrome, real keys |
| `node e2e/signal-forms-browser.mjs` | **37 of 37**, axe 0 violations outside the Day 13 hero (6 states) | mocked network, real Chrome |
| `node e2e/browser-a11y.mjs` (Piece 1 script, unchanged) | **53 of 53**, axe 0 violations (10 states) | mocked network, real Chrome |

Test counts: 239 before Piece 2, 291 after the first implementation (+42 Signal, +10 host), **293** now (+2 reset-semantics
specs). No existing spec was edited, weakened or skipped.

## Before and after the correction

| Run | Before F1 fix | After F1 fix |
|---|---|---|
| `signal-forms-review.mjs` | 49 of 51: both Reactive reopen checks FAIL (Author touched, error shown, `aria-invalid=true`) | 52 of 52 (one check added: mobile) |
| Reactive reopen after Enter in Author | Author `dirty=false touched=true`, 1 error | `dirty=false touched=false`, 0 errors, focus on Author |
| Signal reopen after Enter in Author | passes | passes |

Evidence: `evidence/review/before-correction/` (includes `first-run-with-script-defect-B5.txt`, an earlier run whose step 5
expectation was wrong in the script itself) and `evidence/review/after-correction/` (results, state table, screenshot).

## Reused, not re-run

| Check | Source | Why reused |
|---|---|---|
| Signal real-backend run, 14 of 14 (**real**) | `evidence/initial/real-backend/` | Signal component, schema and requests unchanged in the review |
| Piece 1 real-backend run, 37 of 37 (**real**) | `Day14/piece1/evidence/real-backend/` | not re-run; the only Reactive change is when `reset()` runs after a 201 |

## Integrity of preserved files

`sha256sum -c evidence/original-output/SHA256SUMS.txt`: 12 of 12 OK before the review and 12 of 12 OK after.
`AGENT-BRIEF.md` and `AGENT-OUTPUT.md` hashes are identical before and after (see the final report).

## Not verified

Screen reader behaviour, browsers other than Chrome, real 403/500/503/network against the real API, a real server 400
through the UI. See REVIEW.md, Remaining limitations.

---

# Final verification after the manual-review round (local)

Servers: frontend 4733 (PID 15040) and backend 5733 (PID 33768) were left running for manual verification; 4312 and 5199
untouched. The dev server rebuilt on file changes; no restart.

| Command | Result | Kind |
|---|---|---|
| `npx ng test --watch=false` (once) | 8 files, **303 passed**, 0 failed | mocked, jsdom |
| `npx ng build` | success, no warnings, no budget change; initial 306.73 kB raw / 77.51 kB transfer | local |
| `node e2e/stale-confirmation.mjs` | before **10 of 14** (4 FAIL), after **14 of 14** | mocked, real Chrome |
| `node e2e/submitting-state.mjs` | **5 of 5** | mocked, real Chrome |
| `node e2e/signal-forms-review.mjs` | **52 of 52** | mocked, real Chrome |
| `node e2e/signal-forms-browser.mjs` | **37 of 37**, axe 0 violations outside the Day 13 hero | mocked, real Chrome |
| `node e2e/browser-a11y.mjs` (Piece 1) | **53 of 53**, axe 0 violations | mocked, real Chrome |

Test counts: 239 before Piece 2, 303 now. Targeted run during the correction: `quote-create-host.spec.ts` 20 of 20
(10 new); mutation check with the new effect disabled: 4 of the new tests fail, then restored.

## Reused, not re-run (labelled)
Signal real-backend run 14 of 14 and Piece 1 real-backend run 37 of 37 (**real**). Both corrections since then are
client-side only (a `reset()` timing change and a prompt-clearing effect); no request or contract changed.

## Integrity
`evidence/original-output/SHA256SUMS.txt`: 12 of 12 OK. `AGENT-BRIEF.md` and `AGENT-OUTPUT.md`: hashes identical.
`evidence/manual/`: all 7 files identical to the hashes taken before the review.

## Still manual
Screen reader, browsers other than Chrome, retaking the three screenshots with personal information, real 403/500/503.

---

# Final submission verification

Implementation unchanged since the manual-review round: no source file was edited after the 303-test run, the build and
the browser runs below. Nothing below was executed again for the pull request; it is **reused**, labelled with where it ran.

| Result | Kind | Executed |
|---|---|---|
| `ng test` 303 passed | automated, jsdom, mocked HTTP | previous round |
| `ng build` clean, no warnings | local | previous round |
| Signal browser 37 of 37, Piece 1 browser 53 of 53, review 52 of 52, submitting state 5 of 5 | automated, real Chrome, **mocked** API | previous round |
| Stale confirmation: 10 of 14 before, **14 of 14 after** | automated, real Chrome, **mocked** API | previous round |
| axe: 0 violations outside the Day 13 hero (Signal 6 states, Piece 1 10 states) | automated | previous round |
| Signal against the real API: 14 of 14 | **real** throwaway API | first pass, reused |
| Piece 1 against the real API: 37 of 37 | **real** | Piece 1, reused |
| Manual: `07` offline failure keeps draft and prompt, list 2; `08` POST 201, list GET 200, list 3, form closed, prompt gone, Signal still selected | **manual**, real backend 5733 | by Kavin, after the correction |

CI results are in the pull request, not here (a green CI would be a separate, labelled result).

## Snapshot integrity after the final commit

| Check | Result |
|---|---|
| `sha256sum -c SHA256SUMS.txt` in the working folder | 12 of 12 OK |
| Blobs staged for the final commit vs `SHA256SUMS.txt` | 12 of 12 match (before the `.gitattributes` fix, 5 of 12 did not) |
| Fresh checkout of the final commit, then `sha256sum -c` | see the final report (run after the commit) |
| `AGENT-BRIEF.md`, `AGENT-OUTPUT.md` | hashes unchanged |
| Manual screenshots `04` to `08` | byte-identical to the earlier hashes; `01` to `03` replaced by Kavin (cropped) |
