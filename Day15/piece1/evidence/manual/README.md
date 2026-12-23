# Manual verification evidence

I (Kavin) ran all 12 scenarios myself in Chrome with DevTools, on 23 Dec 2026 between about 18:47 and 19:37 IST. The agent did not drive the browser and did not create any screenshot. The agent only prepared the environment (see below), and at review time it cropped the screenshots and checked them. Nothing here is a CI result.

## Setup

```
Chrome -> ng serve :4315 (dev mode, temporary proxy config) -> fault proxy :5200 -> real Quotes API :5199
```

- Real Week 1 Quotes API, isolated SQLite database, temporary dev credentials. The database started empty. I seeded 12 attributed quotes through the real `POST /api/quotes`.
- The fault proxy forwards everything to the real API. For the retry scenarios it answers `GET /api/*` with a **synthetic** `503` (it sends `X-Fault-Injected: true`). POST requests are never faulted.
- The fault proxy is in the repository: [../../tools/fault-proxy.mjs](../../tools/fault-proxy.mjs). The seed and delete scripts, credentials and logs stay outside the repository. The tracked `proxy.conf.json` was not changed.

## Real versus synthetic

| Kind | Where it appears |
|---|---|
| **Real API response** | 200 lists, the 400 ValidationProblemDetails, the 400 ProblemDetails, login 200, create 201, detail 200, the 404, the final 200 after retries |
| **Synthetic (fault proxy)** | Only the `503` responses in scenarios 06, 07, 08 and 12. In the proxy log they are marked `INJECTED (synthetic)`. |

## Scenarios

| # | Screenshot | What I observed | Real or synthetic |
|---|---|---|---|
| 01 | [01-empty-state.png](01-empty-state.png) | `GET /api/quotes?page=1&size=20` returned `[]` (Response tab). UI shows "No quotes yet". The Status column is hidden by the open Response tab, so the 200 is not visible in the image. | Real |
| 02 | [02-loading-state.png](02-loading-state.png) | Loading skeleton cards under Chrome "3G" throttling. The pending request row is not visible in this capture. | Real (throttled) |
| 03 | [03-successful-quotes.png](03-successful-quotes.png) | 12 seeded quotes, "Showing 12 of 12 loaded quotes", `GET` 200. Full-page capture. | Real |
| 04 | [04-validation-400.png](04-validation-400.png) | `/?size=101` gave 400 with `errors.pagination`. UI: "The Quotes API did not accept this request. Invalid page or size. Size must be between 1 and 100." | Real |
| 05 | [05-problem-details-400.png](05-problem-details-400.png) | `/?page=abc` became `page=NaN` in the API request. 400 ProblemDetails (`title`, `status`, `detail`, `instance`, no `errors`). UI: "The Quotes API could not understand this request. Please try again." | Real |
| 06 | [06-retry-backoff.png](06-retry-backoff.png), [06-retry-timing.json](06-retry-timing.json) | Four `503` responses for one list request (initial attempt plus 3 retries). The first row in the Network list is the earlier page-load 200. Timing is in the JSON; the screenshot does not show timestamps. | 503s synthetic |
| 07 | [07-retry-exhausted.png](07-retry-exhausted.png) | Same run, after the fourth 503. Final message "The Quotes API ran into a problem. Please try again in a moment." and a **Try again** button. | 503s synthetic |
| 08 | [08-recovery.png](08-recovery.png) | I clicked **Try again**. A new request returned real **200 in 35 ms** and the 12 quotes came back. | 200 real |
| 09 | [09-authenticated-post.png](09-authenticated-post.png) | `POST login` 200, `POST quotes` 201 (one create request), `GET` list 200. The tab title went from 12 to 13. Credentials are not visible. | Real |
| 10 | [10-quote-detail.png](10-quote-detail.png) | Quote #13, author Kavin. The `13` response (Preview tab) shows the same `id`, `author` and `text` as the panel. | Real |
| 11 | [11-missing-quote.png](11-missing-quote.png) | After I removed test quote 13, the detail `GET /13` returned **404 once**. UI: "Quote not found. This quote no longer exists. It may have been removed." The list `GET` was 200 with 12 quotes. | Real |
| 12 | [12-transient-recovery.png](12-transient-recovery.png), [12-transient-recovery-timing.json](12-transient-recovery-timing.json) | Three `503`, then real `200`. The list shows 12 quotes. **The text "Quote created." is still visible here; see Finding F1.** | 503s synthetic, 200 real |

06, 07 and 08 are three moments of one run. The Network list is identical, with four 503s of 5, 4, 5 and 4 ms. The proxy log times are UTC. IST is UTC+5:30, so 13:48 UTC matches the 19:18 screenshots.

## Retry timing: expected and measured

Configured delays: 500, 1000 and 2000 ms. The times are proxy arrival times of each attempt. They include the request round trip and timer scheduling, so I expect a small positive overhead.

| | Expected | 06 (4 x 503) | 12 (3 x 503, then 200) |
|---|---|---|---|
| Attempt 1 to 2 | 500 ms | 531 ms | 521 ms |
| Attempt 2 to 3 | 1000 ms | 1018 ms | 1017 ms |
| Attempt 3 to 4 | 2000 ms | 2015 ms | 2032 ms |
| Total, first to last attempt | 3500 ms | 3564 ms | 3570 ms |

The overhead is between 15 and 32 ms per delay, and 64 ms (06) and 70 ms (12) in total. The agent recomputed the intervals from the two JSON files and they match the numbers above.

06 (exhaustion) has four requests in total, which fits at most four attempts. In 12 the fourth request is a 200 from the real API at 14:06:06.551 UTC, and the list is shown.

## What these screenshots do not show

- **01:** the 200 status code. I noted it from the Network list, but this capture has the Response tab open.
- **02:** the pending request.
- **12:** whether an error message flashed between attempts. I have no capture of the intermediate state, so I do not claim either way.
- Status 0 (network failure) cannot be made through the dev proxy. It is covered only by the automated tests.
- A production build was not run in the browser. The dev-only paging override being ignored in production is covered by a unit test only.

## Image handling

- Only the Windows taskbar (the bottom 60 px) was cropped, from the 1920x1080 captures, so they are now 1920x1020. Everything else is unchanged: the browser tab title (it shows the quote count), the address bar, the DevTools Network panel and the application. No pixels were edited. 03 is a full-page capture and was not cropped.
- 10 was first saved as a different capture (only a `favicon.ico` request, no quote detail). At review I replaced it with my 19:30 capture of quote #13.
- The original, uncropped screenshots, including the replaced 10, are kept outside the repository.
- I checked every image by eye for passwords, tokens and Authorization headers and found none. The PNG files contain no metadata. A text scan of the documents and JSON found no secrets either.
