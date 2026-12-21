# Day 13 Piece 2 — Quotes list and detail panel

Extends the Piece 1 Angular 21 app (`Day13/piece1/quotes-ui/`, no duplicate app) with a typed detail panel against the real Quotes API.

| File | Purpose |
|---|---|
| [AGENT-BRIEF.md](AGENT-BRIEF.md) | original instruction, verbatim |
| [AGENT-OUTPUT.md](AGENT-OUTPUT.md) | first generated implementation, untouched |
| [AGENT-OUTPUT-REVISED.md](AGENT-OUTPUT-REVISED.md) | source after review corrections |
| [VERIFICATION.md](VERIFICATION.md) | automated, API and manual evidence, kept separate |

## API contract (verified: source + live backend, see [api-contract.md](evidence/initial/api-contract.md))
- `GET /api/quotes?page&size` → `[{id, author, text}]` (size 1–100, else 400); `GET /api/quotes/{id}` → `{id, author, text}` or 404. Both anonymous.
- List and detail shapes are identical, so `QuoteDetail = Quote`. Risk: if the backend adds detail-only fields, widen `QuoteDetail`; no runtime schema check exists.

## How it works
- **Service:** `getQuotes(page, size)`, `getQuoteById(id)`; one URL constant (`/api/quotes`, works with the dev proxy).
- **State (signals):** list `quotes`, `status`, `errorMessage`, `searchTerm`, computed `filteredQuotes`; detail `selectedId`, `detail` (a `DetailState` union: idle / loading / success / error) and computed `panelOpen`. List and detail never share state, so a detail failure leaves the list visible.
- **Stale responses:** one `select$` subject → `switchMap`. A new selection or a close unsubscribes the previous request, which cancels it. Errors become state inside the inner stream, so the stream survives failures. `takeUntilDestroyed` cleans up.
- **Errors:** detail 404 → "Quote not found" (no retry); other failures → friendly message + retry for the selected id. Response bodies are never shown.
- **UI:** each card has a native `<button>` overlay (keyboard works), selected card highlighted, [`QuoteDetailPanel`](../piece1/quotes-ui/src/app/quotes/quote-detail-panel.ts) slides in from the right (bottom sheet under 900px), Escape closes, focus moves into the panel and returns to the card. A refresh icon button beside Close re-runs the same list + detail refresh (the header refresh button is hidden behind the backdrop on narrow screens); it keeps the old quote visible while spinning and ignores clicks while a refresh is in flight. The panel is non-modal on desktop so another card can be picked while open, hence no focus trap.

## The issue found in review (AI-generated)
The first version assumed an open quote could stay unchanged when the list was refreshed. If the quote was deleted elsewhere the panel kept showing it. Fix: an explicit refresh re-requests the open quote by id. A list cannot prove deletion (it is paginated), so only the detail response decides: 200 updates the panel, 404 shows not found. Details and before/after tests: [VERIFICATION.md](VERIFICATION.md), [before-after.diff](evidence/review/before-after.diff).

## Results (local)
79 tests passed, 0 failed, 0 skipped (34 Piece 1 + 45 new); `tsc` clean; production build with 0 warnings and unchanged budgets. Mutation checks: `switchMap`→`mergeMap` fails 6 tests; removing revalidation fails 7; removing the refresh button's busy guard fails 8 (1 direct, 7 knock-on).

## What I learned
- `switchMap` gives latest-wins and cancellation in one operator, but only if errors are caught *inside* it.
- A paginated list cannot tell "deleted" from "on another page".
- Check the test baseline from the actual commit, not from memory.
- Controlled `Subject`s prove the component drops stale emissions even when HTTP cancellation can't help.

## Limitations
- The detail 404 after an external deletion is covered by automated tests only; the refresh button and repeated-click protection were also run manually in Chrome ([09](evidence/manual/09-detail-revalidation.png), [10](evidence/manual/10-refresh-guard.png)).
- Manual screenshots 03–08 predate the revision; the race run in screenshot 08 is one of two separate runs ([manual-verification.txt](evidence/manual/manual-verification.txt)).
- Keyboard/Escape/focus are covered by jsdom tests only, not manually.
- Detail contract is not runtime-validated; soft-delete behaviour is source-verified only.
- CI has not been run on this branch.

## Run
```powershell
cd Day13\piece1\quotes-ui
npx ng serve --proxy-config ..\evidence\manual\proxy.5181.json   # needs the 5181 backend
npx ng test --no-watch
npx ng build
```
