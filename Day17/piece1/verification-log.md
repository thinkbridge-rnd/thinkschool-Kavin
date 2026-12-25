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

## Live login and quote creation (real, 2026-12-25, test account; `evidence/live-auth-verification.json`)
Through the BFF (`scripts/live-auth.mjs`, password read from the Container App secret into memory only):
| Check | Result |
|---|---|
| Login with wrong password | 401 |
| Login with the test account | 200; response has `access_token`, `refresh_token`, `expires_in` (values not recorded) |
| `POST /api/quotes` without token | 401 |
| `POST /api/quotes` with the user token | 201, body fields `id`, `author`, `text` |
| `POST /api/quotes` with empty author/text | 400 |
| `GET /api/quotes` (Managed Identity read) | 200, contains the created quote |
| `GET /api/quotes/{id}` | 200 |
Browser (real SWA + BFF): sign in on `/login` -> back on `/quotes` with "Sign out" in the nav; created a quote through the form (201,
"Quote created."); list shows 2 quotes; opening a card goes to `/quotes/1` (auth guard allows the signed-in user); 0 page errors.
Screenshots: `evidence/live-signed-in-list.png`, `evidence/live-detail.png`.
**Ownership:** the quote is created with the owner taken from the validated token (API code and tests); the BFF exposes no delete or
owner field, so owner-only deletion was **not** exercised live. Covered by the existing API authorization tests.

## Audit of the `live-auth.mjs` run
- Azure changes by the script: none (it only ran `az containerapp secret show` to read the password into memory).
- Live requests: 2 logins (wrong, valid), 3 create attempts via the API (no token 401, valid 201, invalid 400), 1 list, 1 detail, then the UI flow
  (login, one create, list, one detail). Net effect: **2 quotes created** in production (ephemeral); no updates or deletes of anything.
- Files written: the 3 evidence files above. Nothing was deleted anywhere; `git status` showed only those 3 untracked files.
- Sensitive data: scanned `Day17`, `.github` and the Angular source for the exact password (not found), for JWT-shaped strings (none) and for the
  test email (only in this documentation and deployment.md as the account name). The screenshots show quotes and the nav only: no password
  field, no email, no token. The JSON stores status codes and field names only.
- Two stderr lines were swallowed by my display formatting. The same `az` call pattern (`shell: true`) printed only Node's `DEP0190` deprecation warning when I re-ran it in the leak scan, so that is the likely content; I did not capture the original lines.
- Leak scan by a Node script that holds the password in memory: 201 files under Day17, .github, API extensions/tests and the Angular source, **0 hits**.
- A first attempt of the same command was blocked by a safety check before running; nothing was removed or modified by it.

## Post-merge production deployment (real, 2026-12-25, merge commit `068296a`)
Runs: [Day 17 Azure](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/51761857985), [CI](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/51761857993), [Day 13 Angular](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/51761857983).
| Step | Result |
|---|---|
| Build/test jobs on `main` (`bff-build-test`, `ui-build-test`, CI, Day 13 Angular) | passed |
| `deploy` job, attempt 1 | **failed** at `azure/login`: `AADSTS700213` subject mismatch (immutable-ID subject, see deployment.md) |
| Credential subject corrected (same credential, no role change), failed job re-run | `deploy` passed: OIDC login, BFF image build/push, BFF revision, SWA deploy |
| BFF after deploy | revision `quotes-bff--0000001`, running, image tagged with the merge commit, no env vars, no secrets |
| `quotes-api` | untouched (`day17-4`), not redeployed |

HTTP checks after the deployment (automated `curl`, real production):
| Check | Result |
|---|---|
| SWA `/`, `/quotes`, `/login` | 200 |
| BFF `/health`, API `/health` | 200 |
| BFF `GET /api/quotes?page=1&size=20` (Managed Identity read) | 200 |
| API `GET /api/service/quotes` without a token | 401 |
| BFF `POST /api/quotes` without a token | 401 |
Browser check (real Chrome via script, `scripts/postmerge.mjs`): `/quotes` shows the navbar refresh button; one click sends exactly one request; 0 page errors;
the button is absent on `/login`.
Not exercised live: owner-only deletion, and a Managed Identity write attempt (the BFF exposes no such call). Both are covered only by automated API tests.
