# Day 14 Piece 2: Signal Forms (preview) create-quote form

## Objective
Rebuild the Piece 1 create-quote form with Angular 21.2.28 Signal Forms, keep the Reactive form, and let the user choose
between them with a **Form version** selector. Same API contract, wording and accessibility.

## What was built
- `QuoteCreateSignal` (`Day13/piece1/quotes-ui/src/app/quotes/quote-create-signal.*`, `quote-signal-schema.ts`):
  `form()`, `validate()`, `readonly()`, `submit()`, `[formField]`.
- `QuoteCreateHost` (`quote-create-host.*`): the radio selector, the discard prompt, the busy lock.
- Shared wording in `quote-form-messages.ts`; the Reactive component uses it too.
- `POST /api/quotes` with exactly `{author, text}`, trimmed with the .NET whitespace set; author 1 to 200 and text 1 to
  1000 UTF-16 units. No backend change.

## Documents
| File | Purpose |
|---|---|
| `AGENT-BRIEF.md`, `AGENT-OUTPUT.md` | original brief and first implementation (preserved, unchanged) |
| `REVIEW.md` | review findings, field-state table, manual-review findings, submitting-state explanation, contract-change impact |
| `VERIFICATION.md` | commands, results, before and after, mocked versus real |
| `COMPARISON.md` | Reactive Forms versus Signal Forms from the two real implementations |
| `evidence/INDEX.md` | where every piece of evidence is |

## Findings at a glance
| Id | Finding | Found by | Status |
|---|---|---|---|
| F1 | Reactive form showed a premature error after a successful submit with Enter in Author (blur on removal after `reset()`) | agent noted it during development; reproduced and fixed in the independent review | fixed |
| M1 | "Discard and switch" prompt stayed after a successful create or Cancel | **Kavin's manual review** | fixed; browser regression 10 of 14 before, 14 of 14 after; 10 new tests, both versions; confirmed by hand afterwards (`evidence/manual/07`, `08`) |
| S1 | `dirty`, `touched`, `invalid` read false while submitting | Kavin's manual Console check | explained: framework behaviour of `readonly()`, not changed |

## Verify
```bash
cd Day13/piece1/quotes-ui
npx ng test --watch=false        # 303 passed (last executed before the final manual check)
npx ng build                     # no warnings
node e2e/signal-forms-review.mjs http://127.0.0.1:4733 <outDir>   # dev server needed (ng.getComponent)
node e2e/stale-confirmation.mjs  http://127.0.0.1:4733 <outDir>
node e2e/submitting-state.mjs    http://127.0.0.1:4733 <outDir>
```

## Manual verification after the correction
Offline failure (`07`): draft and prompt kept, list 2. Recovery (`08`): POST 201, list refresh 200, list 3, form closed, prompt gone, Signal Forms still selected. Eight screenshots in `evidence/manual/`.

## Known limitations
Signal Forms is an experimental API. Real 403, 500, 503 and network failures were tested only against the mocked API.
No screen reader and no browser other than Chrome. Manual screenshots were cropped to remove unrelated browser tabs and the taskbar.

## What I should understand for an interview
- Why `reset(value)` clears dirty and touched but setting the value alone does not.
- Why a focused field removed from the DOM can fire `blur` after your reset, and how to order the two.
- Why the discard prompt needs to follow the draft it protects, not live as independent state.
- Why a `readonly()` field reports `dirty()` and `touched()` as false (non-interactive fields are skipped).
- How `submit()` replaces hand-written duplicate-submit and server-error code.
