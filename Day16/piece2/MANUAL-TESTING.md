# Day 16 Piece 2: manual browser verification

Performed by Kavin in Chrome on 2026-12-24 against a throwaway local API database (8 seeded quotes), with DevTools open.
The agent did not run or automate these checks. It inspected every screenshot afterwards and wrote the status column from
what the images show plus the observations Kavin reported. Screenshot details: [evidence/manual/README.md](evidence/manual/README.md).

Status words: **PASS** = the expected result is visible in the evidence or was observed by Kavin. **PARTIAL** = part of the
row is evidenced, the rest is not. **PENDING** = not done by hand.

Kavin's screenshot groups (1 to 12) do not use the same numbers as the original checklist, so the table maps by what was
actually done. Rows M13 and M14 are scenarios Kavin ran that the original checklist did not list.

## Start the app (PowerShell)

```powershell
# Terminal 1: the API of this worktree (http://localhost:5171, Development, SQLite)
cd C:\Users\Kavin\thinkschool-Kavin-day16-piece2\QuotesApi
dotnet run --launch-profile http

# Terminal 2: the Angular dev server (http://localhost:4200, /api is proxied to 5171)
cd C:\Users\Kavin\thinkschool-Kavin-day16-piece2\Day13\piece1\quotes-ui
npm ci            # only if node_modules is missing
npx ng serve
```

Sign-in needs a development user from User Secrets (`SeedUser:Email`, `SeedUser:Password`) and `Jwt:SigningKey`; see
`Day16/piece1/MANUAL-TESTING.md`. No credential, token or test account is recorded in this repository. The list works
without signing in; creating a quote and opening a detail page need it.

## Result by original checklist row

| # | Check | Evidence | Status | What was observed / what is not shown |
|---|---|---|---|---|
| M1 | First load | [M1-first-load](evidence/manual/M1-first-load.png), [M1-response-bare-array](evidence/manual/M1-response-bare-array.png) | **PASS** | One `GET /api/quotes?page=1&size=20`, HTTP 200, bare array of 8 quotes with fields `id`, `author`, `text`. 8 cards, "Showing 8 of 8 loaded quotes", tab title `Quotes Explorer (8)`. The brief skeleton before the cards was not captured on this load (the skeleton is shown in M7). |
| M2 | Search is local | [M2-author-search](evidence/manual/M2-author-search.png), [M2-text-search](evidence/manual/M2-text-search.png) | **PASS** | `kavin` returned 1 match (author "Kavin"); `code` returned Linus Torvalds. The Network panel stayed empty, so filtering made zero additional requests. The terms were typed in lower case and matched a capitalised author, which shows case-insensitive matching; an UPPER-case term was not typed. |
| M3 | No matches | [M3-no-matches](evidence/manual/M3-no-matches.png), [M3-clear-search](evidence/manual/M3-clear-search.png) | **PASS** | `xyz837` returned 0 of 8 and "No matching quotes" (not "No quotes yet"). Clearing the search restored all 8 quotes. No requests in either image. |
| M4 | Refresh keeps the list | [M4-slow-refresh](evidence/manual/M4-slow-refresh.png), [M4-refresh-success](evidence/manual/M4-refresh-success.png) | **PASS** (observation) | Kavin observed the refresh button spinning while the existing quotes stayed on screen. Slow refresh requests took about 10 s (10.02 s and 10.03 s in the image; the first row there, 2.04 s, was a shorter earlier request). A 3G refresh took 2.02 s. The images were taken after the requests finished, so the spinning state itself is not in a screenshot. |
| M5 | Refresh failure and recovery | [M5-refresh-failure](evidence/manual/M5-refresh-failure.png), [M5-refresh-recovery](evidence/manual/M5-refresh-recovery.png) | **PASS** | DevTools Offline: four failed GETs (the HTTP interceptor's attempts), banner "Couldn't refresh quotes. Showing the last list loaded..." with Try again, the 8 loaded quotes still shown. After going back online the recovery GET returned HTTP 200 in 26 ms and the banner was gone. |
| M6 | Initial failure and retry | [M6-initial-load-failure](evidence/manual/M6-initial-load-failure.png), [M6-retry-success](evidence/manual/M6-retry-success.png) | **PASS** | Request blocked with DevTools "Request conditions": dedicated full-page "Couldn't load quotes" with Try again (4 blocked attempts). After unblocking, Retry returned HTTP 200 in 21 ms and the 8 quotes loaded. The failure is forced from the browser; it is not a real API defect. |
| M7 | Slow network, double click | [M4-slow-refresh](evidence/manual/M4-slow-refresh.png), [M11-repeated-refresh](evidence/manual/M11-repeated-refresh.png) | **PARTIAL** | A slow profile was used and the requests ran one at a time (see M13 below). Clicking refresh twice quickly and the second click being ignored while the button is disabled was **not** captured. |
| M8 | Back from detail | [M8-before-navigation](evidence/manual/M8-before-navigation.png), [M8-after-navigation](evidence/manual/M8-after-navigation.png) | **PARTIAL** | Search `kavin` was preserved after opening quote ID 8 (signing in on the way) and returning; one revalidating `GET /api/quotes` came from `quotes-store.ts:129` after the detail `GET 8`. "No skeleton on Back" and "scroll restored" were not captured. There is one more list GET between the login and the detail request that the image does not explain. |
| M9 | Create then refresh | [M9-create-refresh](evidence/manual/M9-create-refresh.png), [M9-updated-search](evidence/manual/M9-updated-search.png) | **PASS** | `POST /api/quotes` returned 201, followed by `GET /api/quotes?page=1&size=20` 200 (`quotes-store.ts:134`). Loaded count went from 8 to 9 and tab title to `(9)`. Searching `kavin` then showed 2 of 9. The create form was closed in the images. |
| M10 | Search kept across refresh | none | **PENDING** | Not done by hand (the typed term plus a refresh click). Covered by the automated Chrome run and unit tests, which are not manual evidence. |
| M11 | Existing features | [M8-after-navigation](evidence/manual/M8-after-navigation.png), [M9-create-refresh](evidence/manual/M9-create-refresh.png) | **PARTIAL** | Sign-in, the detail request (`GET 8`, `GET 9`) and creating a quote while signed in all worked. `/quotes/abc`, sign out then deep link `/quotes/1`, and view transitions were not captured. |
| M12 | Look and feel | [M12-final-ui](evidence/manual/M12-final-ui.png), [M5-refresh-failure](evidence/manual/M5-refresh-failure.png) | **PASS** (visible UI only) | Final public list shows nine quotes in the emerald, white and tangerine design, and the refresh banner text is readable. This is a visual judgement; there was no side-by-side with Piece 1, and no unobserved form validation or interaction is claimed. |

## Extra scenarios Kavin ran

| # | Check | Evidence | Status | What was observed / what is not shown |
|---|---|---|---|---|
| M13 | Repeated slow refreshes | [M11-repeated-refresh](evidence/manual/M11-repeated-refresh.png) | **PASS** (sequential only) | Three slow refreshes each completed with HTTP 200 in about 10.03 s, one after another, and the list stayed at 9 quotes. This shows **sequential** repeated requests. It does **not** show a request being cancelled or two requests overlapping. Cancellation and stale-response safety are shown by the deterministic automated tests and the mutation check ([AGENT-REVIEW-AND-FIXES.md](AGENT-REVIEW-AND-FIXES.md), [VERIFICATION.md](VERIFICATION.md)). |
| M14 | Empty API answer and loading state | [M10-empty-api-response](evidence/manual/M10-empty-api-response.png), [M7-loading-skeleton](evidence/manual/M7-loading-skeleton.png) | **PASS** | `GET /api/quotes?page=2&size=20` returned `[]` and the page showed "No quotes yet" (an empty answer, different from "No matching quotes"). While blocked requests were being retried the page showed six skeleton cards. That image shows the loading state during blocked retries; it is **not** evidence of a successful throttled first load. |

## Notes

* M5 and M6 force failures from the browser (Offline, Block request URL). They show how the Angular code reacts, not a defect in the real API.
* A malformed 200 response was **not** tried by hand. It is covered by the simulated tests in [AGENT-REVIEW-AND-FIXES.md](AGENT-REVIEW-AND-FIXES.md).
* Optional (dev build only): `http://localhost:4200/quotes?size=101` forces a real backend `400`; `?size=2&page=2` shows page 2 with 2 items. Production builds ignore these.
