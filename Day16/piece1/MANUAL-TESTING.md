# Manual browser verification: Day 16 Piece 1

**Overall status: PARTIAL.** Kavin ran part of this checklist in their own Chrome and saved 12 evidence items (listed in
section 4a). Rows below are marked PASS only where that evidence shows the whole expected result, PARTIAL where only part
of it was observed, and PENDING where nothing was observed. The automated Chrome runs in
[VERIFICATION.md](VERIFICATION.md) sections 7 and 9 are **not** manual evidence and are never used to mark a row PASS.

## 0. Before you start (important)

Your currently running processes are from **older worktrees**: the API on port 5171 runs from
`thinkschool-Kavin-day14-piece2`, and the dev server on 4200 was started with `ng serve` from a worktree that I did not
identify. To test Day 16 you must run the frontend from the Day 16 worktree (stop the old dev server yourself first;
I did not touch either process).

## 1. Start the backend (PowerShell)

The API on 5171 already answers the same contract, so you may keep it. To run the Day 16 checkout's own API instead:

```powershell
# stop the old API yourself first if it is still using port 5171
cd C:\Users\Kavin\thinkschool-Kavin-day16\QuotesApi
dotnet run --launch-profile http        # http://localhost:5171, Development, SQLite file quotes.db
```

## 2. Start the frontend (PowerShell)

```powershell
cd C:\Users\Kavin\thinkschool-Kavin-day16\Day13\piece1\quotes-ui
npm ci                                  # first time only
npx ng serve                            # http://localhost:4200, /api is proxied to http://localhost:5171
```

Open <http://localhost:4200/> in Chrome (a second run in Firefox or Safari is useful for the fallback check).

## 3. Getting valid local login credentials safely

The API creates **one development user at startup** from User Secrets (`SeedUser:Email`, `SeedUser:Password`), only in the
Development environment. Your machine's User Secrets already contain those two keys (I listed key **names** only and never
read the values).

* Use that email and password. If you forgot them, view them **in your own terminal** (never paste them into chat, a
  screenshot, an issue or a commit):
  `dotnet user-secrets list --project C:\Users\Kavin\thinkschool-Kavin-day16\QuotesApi`
* To create or change them:
  ```powershell
  dotnet user-secrets set "SeedUser:Email" "you@example.test" --project C:\Users\Kavin\thinkschool-Kavin-day16\QuotesApi
  dotnet user-secrets set "SeedUser:Password" "<a long password only you know>" --project C:\Users\Kavin\thinkschool-Kavin-day16\QuotesApi
  ```
  then restart the API. The user is only created if that email does not exist yet.
* The database starts empty. After signing in, use the **Create Quote** form on `/quotes` to add two or three quotes.
* Never commit `quotes.db`, secrets or screenshots that show tokens (hide the Network "Authorization" header and
  any response containing `access_token`).

## 4. Checklist (all PENDING)

Mark each row yourself. "Evidence" = the file you save under `evidence/manual/`.

| # | Steps | Expected | Status | Evidence |
|---|---|---|---|---|
| 1 | Signed out, open `/` | URL becomes `/quotes`, list shows | PENDING | |
| 2 | Signed out, click a card | Goes to `/login?returnUrl=%2Fquotes%2F<id>`, notice "Sign in to view this page." No `/api/quotes/<id>` request in Network | PENDING | |
| 3 | Sign in on that page | Lands on `/quotes/<id>` showing the quote; one GET `/api/quotes/<id>` | PENDING | |
| 4 | Press browser Back from the detail page | Goes to the list, **not** to the login form | PENDING | |
| 5 | Signed in, on the detail page, press F5 | Back to `/login?returnUrl=...` (memory-only token, expected) | PENDING | |
| 6 | Open `/quotes/abc`, `/quotes/0`, `/quotes/-1`, `/quotes/2147483648` (signed in) | "That isn't a valid quote link"; **no** request in Network | PENDING | |
| 7 | Open `/quotes/999999` (signed in) | "Quote not found", no Try again button, one request answered 404 | PENDING | |
| 8 | Stop the API, open a valid `/quotes/<id>` | After the short automatic retries, a friendly "Can't reach the Quotes API" with **Try again**; start the API and press it: quote loads | PENDING | |
| 9 | Open `/login?returnUrl=https://evil.example` and sign in | Ends on `/quotes`, never leaves the site (also try `//evil.example`) | PENDING | |
| 10 | Open `/some/unknown/page` | Friendly "Page not found" with a link to the list | PENDING | |
| 11 | Type a search term, open a card, press Back | List returns at once, same search text, no loading skeleton | PENDING | |
| 12 | Open DevTools Network (disable cache), visit `/quotes` signed out | The `quote-detail-page` chunk is **not** downloaded; it appears only after you open a quote | PENDING | |
| 13 | List -> detail -> Back in Chrome/Edge | The card visibly morphs/fades into the detail and back (judge smoothness yourself) | PENDING | |
| 14 | Windows Settings > Accessibility > Visual effects > Animation effects **off** (or DevTools > Rendering > Emulate `prefers-reduced-motion: reduce`), repeat #13 | Navigation is instant, no animation | PENDING | |
| 15 | Same flow in a browser without view transitions (e.g. older Firefox) | Navigation works normally, no animation, no console errors | PENDING | |
| 16 | Keyboard only: Tab to "Skip to main content", Enter; open a card with Enter | Focus moves to the main area; after navigation focus is in main; visible focus rings | PENDING | |
| 17 | Narrow the window to about 375 px | Header, list, detail and login stay usable, no horizontal scroll | PENDING | |
| 18 | Sign out (header) on a detail page | Credentials cleared, you are on `/quotes`, header shows Sign in | PENDING | |
| 19 | Sign in, wait until the token lifetime ends (default 15 minutes; or `AccessTokenMinutes` lowered locally), then open a detail link | Redirected to login with "Your session expired" | PENDING | |
| 20 | Existing features: refresh button, create quote (Reactive and Signal form), search | Still work as in Day 14/15 | PENDING | |

## 4a. The 12 evidence items (Kavin's own browser)

| File | What it shows |
|---|---|
| [01-authenticated-quotes-list.png](evidence/manual/01-authenticated-quotes-list.png) | Signed in (header shows Sign out): list with 2 quotes. Renamed from `01-public-quotes-list.png`, which was a misleading name |
| [02-auth-guard-redirect.png](evidence/manual/02-auth-guard-redirect.png) | Anonymous `/quotes/1` redirected to `/login?returnUrl=%2Fquotes%2F1` |
| [03-auth-guard-pass.png](evidence/manual/03-auth-guard-pass.png) | Signed in, `/quotes/1` shows the quote |
| [04-before-lazy-loading.png](evidence/manual/04-before-lazy-loading.png) | Dev-server Network (JS filter) on `/quotes`; truncated, not proof of an absent chunk |
| [05-after-lazy-loading.png](evidence/manual/05-after-lazy-loading.png) | `chunk-AGA5VWLI.js` 31.2 kB, 200, initiator `app.routes.ts:24`, plus the detail component, after opening a quote |
| [06-real-detail-api.png](evidence/manual/06-real-detail-api.png) | `/quotes/2`: real response `{"id":2,"author":"Kavin","text":"Practice make a man perfect"}` and the page shows Quote #2 |
| [07-invalid-route-param.png](evidence/manual/07-invalid-route-param.png) | `/quotes/abc`: invalid-link state; the only request listed is the earlier login POST |
| [08-quote-not-found.png](evidence/manual/08-quote-not-found.png) | `/quotes/999999`: one GET 404, "Quote not found" |
| [09-refresh-return-url.png](evidence/manual/09-refresh-return-url.png) | After refreshing `/quotes/2`: login with `returnUrl=%2Fquotes%2F2` |
| [09b-return-after-login.png](evidence/manual/09b-return-after-login.png) | Login POST 200, then detail GET 200, `/quotes/2` restored |
| [10-view-transition.mp4](evidence/manual/10-view-transition.mp4) | Recording of list -> detail -> back/forward (audio track removed, see evidence/manual/README.md) |
| [11-public-quotes-list.png](evidence/manual/11-public-quotes-list.png) | Signed out (header shows Sign in): public list with the same 2 quotes |

## 5. Reporting a defect

If something fails, record: the row number, the URL, what you saw, what you expected, browser and version, and a screenshot.
Do not paste tokens or passwords. Only record defects you actually observed.
