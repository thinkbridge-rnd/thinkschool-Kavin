# REVIEW: independent review and corrections (Day 14 Piece 1)

Scope: the generated create-quote form in `Day13/piece1/quotes-ui/`. `AGENT-BRIEF.md`, `AGENT-OUTPUT.md` and
`evidence/original-output/` were **not edited** (checksums verified, see VERIFICATION.md). No backend change, no
budget change, no commit. Labels: **mocked** = API faked in the browser or `HttpTestingController`; **real** = throwaway
instance of the unmodified API.

## Findings and corrections

| # | Finding | Confirmed? | Fix | Before / after |
|---|---|---|---|---|
| 1 | Sticky nav covers the Author label and hint after an invalid submit | **Yes**, desktop and mobile, Author and Text fields. Cause: focus only reveals the control; if the control is already in the viewport the browser does not scroll, so the label above it stays under the bar. | After focusing a field, `scrollIntoView({block:'nearest'})` on its `.field` block, with CSS `scroll-margin-top: 5rem` (nav is about 65px). Focus uses `preventScroll` so there is one scroll. | Geometry test: **0 of 4 pass before, 4 of 4 after** (`evidence/review/before`, `evidence/review/after`; label top was -2px under a nav ending at 65px). |
| 2 | Opener and submit share the name "Create Quote" | Yes | Submit button now reads **"Submit quote"** ("Creating…" while busy). Opener, heading and brief wording unchanged. Visible text equals accessible name, so no label-in-name problem. | Browser: names differ; `getByRole` finds exactly one of each. |
| 3 | Unchanged server-rejected value can be POSTed again | **Yes**: 3 identical submits after a 400 sent 3 POSTs (`evidence/review/before-items-2-5`). | `submit()` returns early, focusing the first field that still carries a server error. Editing that field clears its error (existing behaviour) and re-enables sending. 500/503/403/network and 401 set no field errors, so those retries stay possible. | Browser and unit: unchanged resubmit sends 0 extra POSTs; after an edit, or after a 503, a user-initiated POST is sent. |
| 4 | Created quote beyond the first 20 is not identified | Yes: message was always "Quote created." | `created` now emits the `Quote`. The explorer passes the displayed list (or `null` while loading or failed) to the form. After the refreshed list arrives, if the id is absent the status reads "Quote created as number N by AUTHOR. The list shows only the first 20 quotes, so it is not displayed here." A displayed quote keeps "Quote created."; a 201 with an unreadable body keeps it too. | Browser (25 seeded quotes): before = short message, after = full message; displayed case unchanged. |
| 5 | Reauthentication keeps the draft, no auto-resubmit | **Already correct**, now proven | none | Browser and unit: after 401 and sign-in, 0 POSTs, draft intact, status "Signed in."; the next user submit sends exactly one. |
| 6a | Unused properties | Yes: `maxAuthor`, `maxText` on `QuoteCreate` | removed | tsc clean, tests pass |
| 6b | axe `region` (moderate) on the Day 13 hero in every state | Yes | `<section class="hero" aria-labelledby="hero-title">` and `<h1 id="hero-title">`: the hero becomes a named region | axe: **0 violations in all 10 states** (was 1 per state) |
| 6c | axe "needs review" colour contrast over the gradient | Investigated, no code change | `e2e/contrast-review.mjs` samples the real rendered pixels behind each text node. 21 of 23 nodes pass at the WCAG threshold. The 2 below-threshold readings (`#search`, mobile opener) are sampler artifacts: the clip included the search icon / button edge. Their colours were checked by formula instead: search text 14.75:1, placeholder 6.20:1, opener white on #006b50 6.52:1. | `evidence/review/contrast-sampling.json`. Still **pending manual** check by a person. |

## Final pass (submission readiness)

- The sign-in notice and the unknown-outcome advice said "choose Create Quote again" for the submit action. Now "Submit quote again" (`quote-create.ts`, `quote-api-errors.ts`). The opener keeps "Create Quote". No test asserted the old wording.
- DOM review: closed page = 1 form (search); open and signed out = 3 forms (search, sign-in, create), none nested, no duplicate ids; signed in = 2 (search, create), as in manual screenshot 13. Four quotes give four `article` elements. Probe run in Chrome against the live app with mocked list (automated).
- Manual screenshots: 14 files inspected; no credential or token visible; browser tabs, profile icons, DevTools and (in some) the taskbar are visible. Inventory in `evidence/INDEX.md`. One file renamed to `01-initial-form.png`.

## Contract-change impact

- Visible text of the submit button changed ("Create Quote" to "Submit quote"). Anything that finds it by text breaks. The tests
  and scripts use `button[type=submit]`; the keyboard Tab-order assertions in `e2e/browser-a11y.mjs` were updated. The original
  snapshots keep the old text.
- `QuoteCreate.created` changed from `output<void>` to `output<Quote>`; new `listedQuotes` input. The only consumer is the explorer.
- The hero is now a landmark region named "Words worth keeping." (screen readers list it).
- No HTTP, API or request-shape change. The real run still sends exactly `{author, text}`.

## Limits and pending manual verification

- Geometry is verified in Chrome only (desktop 1280x700, mobile 375x667). Safari and Firefox were not run.
- The "first 20" number comes from the length of the list returned. If the API returned fewer than 20 and still lacked the
  quote (deleted meanwhile), the text would say "first N". Rare and harmless.
- A server 400 without field names still allows an unchanged resubmit (nothing to compare against).
- **Manual, not done:** screen reader pass (announcement of the longer status text), keyboard pass by a person, contrast by eye
  over the hero gradient, one real run with your own dev account.
- Targeted mutation check only (no broad mutation testing): removing the item 3 guard and the item 4 comparison made exactly
  those browser checks fail (11 of 16 passed); restoring them gives 16 of 16.

## What I should understand for an interview

- Why a sticky header hides content on focus, and `scroll-margin-top` versus `scroll-padding`.
- Why the browser does not scroll when the control is "visible" but its label is not.
- Why accessible names must differ for different actions, and label-in-name (WCAG 2.5.3).
- Why a client must not resend a request the server already rejected, yet transient errors stay retryable and POST is never retried automatically.
- Why an `effect` waits for the refreshed list, and why `null` means "not loaded yet".
- What automated axe can and cannot prove ("needs review" is not a pass).
