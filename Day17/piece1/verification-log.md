# Verification log

Labels: **automated** (tests), **real** (against live Azure), **simulated** (browser-level fault injection).

## Automated tests (local)
| Suite | Result |
|---|---|
| `Quotes.Tests.Unit` | 345 passed |
| `Tests.Domain` | 29 passed |
| `Quotes.Tests.Integration` (SQLite) | 527 passed, including 16 new in `ServiceReadAuthorizationTests` |
| `Quotes.Tests.SqlServer` | not run locally; **passed in GitHub CI** on commit df12773 (SQL Server 2022 Testcontainers job) |
| `Quotes.Bff.Tests` (new) | 34 passed |
| Angular (`ng test`) | 479 passed (473 measured before the refresh-button work; new: API URL/trust tests, shell refresh tests) |
| Angular production build | passes; initial bundle 279.88 kB raw / 78.44 kB transfer (was 274.21 / 76.21 before Day 17) |

Mutation checks: removing the double-click guard fails `refresh_DoubleClickInTheSameTask_SendsOneRequest` (confirmed, guard restored).
Earlier in the run the retry-safe allow-list test failed when the new endpoints were marked retry-safe (see troubleshooting.md).

## Real, live checks (2026-12-25)
| Check | Result |
|---|---|
| SWA `/`, `/quotes`, `/login`, `/quotes/1` (direct URL) | 200 each |
| BFF `/health` | 200 `{"status":"Healthy"}` |
| API `/health` | 200 |
| BFF `GET /api/quotes?page=1&size=20` | 200 `[]` through Managed Identity (first call 9.5 s cold start) |
| BFF `GET /api/quotes/1` | 404 passthrough (no quotes exist) |
| API `GET /api/service/quotes` without token | 401 |
| BFF `POST /api/quotes` without user token | 401 (never uses the MI) |
| BFF `POST /api/auth/login` wrong password | 401 from the API ("Invalid email or password.") |
| CORS preflight from the SWA origin | 204, `access-control-allow-origin` = SWA origin only |
| CORS from `https://evil.example` | no `access-control-allow-origin` header |
| Pagination `size=101` | 400 (automated) |
| Valid MI token succeeds | yes, see managed-identity.md |

Not performed: live login and quote creation with real user credentials (none were available), so ownership on creation
is verified only by the unchanged API tests and the BFF forwarding tests.

## Browser checks (real browser against production, `evidence/browser-verification.json`)
| Check | Desktop 1280x800 | Mobile 390x844 |
|---|---|---|
| Refresh button in nav, 44x44, after "Sign in", inside the nav right edge | yes | yes |
| Button inside hero | no | no |
| Horizontal scroll | none | none |
| Two synchronous clicks -> API requests | 1 | 1 |
| Full page reload on refresh | no | no |
| Button on `/quotes/1` | absent | absent |
| `title` / `aria-label` | "Refresh quotes" | "Refresh quotes" |

Screenshots: `evidence/desktop-list.png`, `mobile-list.png`, `*-refreshing.png`, `desktop-loading-state.png`
(real API, responses delayed 3 s: **simulated** delay), `desktop-error-state.png` (**simulated**: BFF requests aborted; shows
"Couldn't load quotes" with "Try again"). The empty state ("No quotes yet") is the **real** API response.
`*-refreshing.png` may show the button already enabled: the real request completes in under 100 ms when warm.
Search text, sign-in state and paging are held by the existing Signals store and the refresh uses the same `refresh()`
call, unit-tested to keep the list visible until the new response arrives.

## Accessibility
Lighthouse accessibility 100 on all runs (before and after prerendering). `e2e/browser-a11y.mjs` (Playwright + axe-core, API
**mocked** at the browser layer, local dev server on port 4300) after fixing the outdated keyboard-trap selector:
**53/53 checks passed, 0 axe violations across 10 states** (including "no keyboard trap" and mobile 375 px). Output: `evidence/a11y-run/`.

## Live refresh behaviour (real, after prerendering; BFF response delayed 2 s by the browser to make the state observable)
Two synchronous clicks plus one click on the disabled button produced **1** BFF request; during loading the button was
`disabled` and `spinning`; afterwards it was enabled again. No console errors or hydration warnings on `/quotes`, `/login`, `/`,
`/quotes/1` (redirects to `/login` when signed out) and an unknown path.

## GitHub CI (real, `gh pr checks 66`, commit df12773)
Day 17 Azure: `bff-build-test` pass (1m3s), `ui-build-test` pass (27s), `deploy` skipping (by design, no OIDC variables).
CI: Build and test pass, SQL Server 2022 integration pass, Coverage gate pass. Day 13 Angular: pass. These are CI results for that
commit only; the prerender commit is verified locally and live, and its CI result is shown on the PR after it is pushed.

## Still not verified live
Login and quote creation with real credentials: the production API has no registration endpoint and the seed user exists only in
Development, so no authorised test account is available. A read-only Managed Identity writing was **not** exercised live (the BFF has
no such path); it is proven by `ServiceReadAuthorizationTests` (403, nothing written) and by `GrantsEdit` using only `RequiredAppRole`.

## Secret scan
Pattern scan (client secrets, private keys, JWT-shaped strings) over Day17, the workflow and the Angular source/public:
no real hits (one false positive: an `input[type="password"]` selector in a spec).
