# Evidence index (Day 14 Piece 2)

Labels: **mocked** = API faked; **real** = unmodified API, throwaway instance; **manual** = done by hand by Kavin;
**original** = preserved, never edited. The stale confirmation issue (M1) was found by Kavin's manual review.

| Folder | What it holds | Kind |
|---|---|---|
| `original-output/` | 12 byte-exact snapshots of the first implementation, `SHA256SUMS.txt` (12 of 12 OK in the folder, in the committed blobs and in a fresh checkout), plus a scoped `.gitattributes` (`* -text`) so line endings are never converted | original |
| `initial/browser-mocked/` | Signal browser run, 37 checks, axe, 8 screenshots | mocked, real Chrome |
| `initial/browser-mocked-reactive-regression/` | Piece 1 browser script on the new build, 53 checks | mocked, real Chrome |
| `initial/real-backend/` | Signal against a throwaway real API, 14 checks, 2 screenshots | real |
| `initial/VERIFICATION.md` | first-pass results | n/a |
| `review/before-correction/` | `signal-forms-review.mjs` before the reset fix: Reactive reopen FAILS (49 of 51); includes `first-run-with-script-defect-B5.txt` | mocked, real Chrome |
| `review/after-correction/` | same script after the fix (52 of 52), `state-table.md`, `mobile-selector-confirm.png`, signal and Piece 1 re-runs | mocked, real Chrome |
| `review/stale-confirmation/before/` | stale prompt reproduction: 10 of 14, 4 FAIL, 4 screenshots | mocked, real Chrome |
| `review/stale-confirmation/after/` | after the host fix: 14 of 14, 4 screenshots | mocked, real Chrome |
| `review/submitting-state/` | field and form state while `submitting()` is true: 5 of 5 | mocked, real Chrome |
| `review/final/` | final re-runs: review 52 of 52, signal 37 of 37, Piece 1 53 of 53 | mocked, real Chrome |
| `manual/` | Kavin's **8** screenshots and a README: `01` to `06` before the correction, `07` and `08` after it (offline failure keeps draft; recovery 201, list 200, 2 to 3 quotes, prompt gone). `01` to `03` cropped by Kavin for privacy (no tab titles, no taskbar); `06` renamed by Kavin; I edited none | manual |

Real-API results from the first pass (`initial/real-backend/`, 14 of 14) and Piece 1 (`Day14/piece1/evidence/real-backend/`,
37 of 37) were **reused**, not re-run, after the two later corrections (both are client-side only).

No credentials or tokens are stored in any folder here. The manual screenshots were cropped for privacy: see `REVIEW.md`,
Privacy findings.
