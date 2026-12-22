# Day 14 Piece 1: accessible Reactive Form for `POST /api/quotes`

## Objective
Add an accessible, typed Reactive Form to the existing Angular Quotes Explorer (`Day13/piece1/quotes-ui/`, the only Angular app) that
creates a quote through the real authenticated API, keeps the draft safe, and reports every outcome clearly. Workflow: an AI agent
generated the first version, then an independent review found and fixed real defects. The original is preserved.

## Documents
| File | Purpose |
|---|---|
| [AGENT-BRIEF.md](AGENT-BRIEF.md) | Original brief given to the agent (unchanged) |
| [AGENT-OUTPUT.md](AGENT-OUTPUT.md) | Original generated output and its first results (unchanged) |
| [REVIEW.md](REVIEW.md) | Review findings, fixes, contract-change impact |
| [VERIFICATION.md](VERIFICATION.md) | Verification matrix |
| [evidence/INDEX.md](evidence/INDEX.md) | Every evidence file, with kind and the manual screenshot inventory |

## Implementation (links under `Day13/piece1/quotes-ui/src/app/`)
- Form: [quote-create.ts](../../Day13/piece1/quotes-ui/src/app/quotes/quote-create.ts), [.html](../../Day13/piece1/quotes-ui/src/app/quotes/quote-create.html), [.css](../../Day13/piece1/quotes-ui/src/app/quotes/quote-create.css)
- Validators (.NET whitespace, trim then 1..200 / 1..1000): [quote-validators.ts](../../Day13/piece1/quotes-ui/src/app/quotes/quote-validators.ts)
- API error mapping: [quote-api-errors.ts](../../Day13/piece1/quotes-ui/src/app/quotes/quote-api-errors.ts)
- Sign-in, in-memory token, interceptor: [auth/](../../Day13/piece1/quotes-ui/src/app/auth/)
- Form state as signals: [forms/control-view.ts](../../Day13/piece1/quotes-ui/src/app/forms/control-view.ts)
- Browser scripts: [e2e/](../../Day13/piece1/quotes-ui/e2e/) (`browser-a11y`, `real-backend`, `review-regressions`, `contrast-review`)
- Original snapshots: [evidence/original-output/](evidence/original-output/)

## Real API contract (observed on the unmodified API, 26 API checks, `evidence/review/real-backend-run.txt`)
| Case | Result |
|---|---|
| Login | 200 with `access_token`, `refresh_token`, `expires_in` |
| POST without or with invalid token | 401 |
| Valid POST | 201, `Location: /api/quotes/{id}`, body exactly `{id, author, text}`, values trimmed |
| Extra body fields (`id`, `ownerId`) | ignored; id assigned by the server |
| Empty, whitespace or null fields | 400 problem+json, `errors.author` / `errors.text` |
| Limits | author 200 ok, 201 rejected; text 1000 ok, 1001 rejected; counted after trim, in UTF-16 units (100 emoji = 200) |
| U+FEFF only | accepted (.NET keeps it); U+0085 only, NBSP, U+3000 only: rejected |
| Malformed JSON / non-JSON content type | 400 without stack trace / 415 |

## Genuine bugs found in the generated output and fixed
Sticky nav hid the Author label and hint; opener and submit shared one name; an unchanged server-rejected value could be POSTed
again; a quote outside the first 20 was not identified. Details, before and after: [REVIEW.md](REVIEW.md). In this final pass the
sign-in and retry notices also said "Create Quote again" for the submit action; they now say "Submit quote again".

## Contract changes
Submit button text "Submit quote"; `QuoteCreate.created` emits the `Quote`; new `listedQuotes` input; hero is a named region.
No HTTP or backend change.

## Results at a glance (all local; no CI run exists)
239 Angular tests, production build with 0 warnings, 53 keyboard and browser checks, 0 axe violations in 10 states, 16 review
regression checks, 37 real-API checks, 14 manual screenshots. Matrix and kinds: [VERIFICATION.md](VERIFICATION.md).

## Known limitations
No screen-reader test; Chrome only; manual contrast over the hero gradient not judged by a person; real 403, 500 and 503 not
reproduced (mocked only); a 400 without field names still allows an unchanged resubmit; token is memory-only, so a reload signs out.

## What I should understand for an interview
Why validators mirror the server (trim first, .NET whitespace, UTF-16 length); why `aria-describedby` lists the error first;
why POST is never retried automatically and a failed outcome says "unknown"; why a 400 value is not resent unchanged; how a sticky
header breaks focus visibility; what automated axe can and cannot prove; the difference between mocked and real evidence.
