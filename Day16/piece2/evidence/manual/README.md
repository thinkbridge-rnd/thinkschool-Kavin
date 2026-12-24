# Manual evidence: Day 16 Piece 2

Screenshots taken by Kavin in Chrome (DevTools Network open, "Disable cache" on) on 2026-12-24 against a throwaway local
API database with 8 seeded quotes. The agent did not create, edit, crop or regenerate any file in this folder; the
originals are kept as taken. The agent only inspected each image and wrote the table below.

**20 PNG files** (the brief expected 19 items; the folder holds 20 because M1 to M6, M8 and M9 have two images each).
No two files are the same image. The sign-in password is not visible in any of them; only the `login` request row
appears in M8 and M9 (no payload, no headers, no token). The Windows taskbar is visible in most of them (unrelated app
icons, no credentials); it was left in place so the originals stay untouched.

"Group" is the numbering of Kavin's screenshots. The original checklist numbering is in
[../../MANUAL-TESTING.md](../../MANUAL-TESTING.md), which maps every group to a checklist row.

| File | Group | What the image actually shows |
|---|---|---|
| [M1-first-load.png](M1-first-load.png) | 1 | `localhost:4200/quotes`, tab title `Quotes Explorer (8)`, 8 cards, "Showing 8 of 8 loaded quotes". Network: one `GET quotes?page=1&size=20`, `200 OK`, `Content-Type: application/json`, request headers shown (no `Authorization` header). |
| [M1-response-bare-array.png](M1-response-bare-array.png) | 1 | Same page, Response tab: a JSON array `[ {id:1,author:"Ada Lovelace",text:...}, ... id 8 "Kavin" ]`. Only `id`, `author`, `text` are visible. The last item's text is cut at the panel edge. |
| [M2-author-search.png](M2-author-search.png) | 2 | Search `kavin`: tab `Quotes Explorer (1)`, "1 of 8 loaded quotes match", one card (Kavin). Network panel empty (no request). |
| [M2-text-search.png](M2-text-search.png) | 2 | Search `code`: tab `(1)`, "1 of 8 loaded quotes match", Linus Torvalds card ("...Show me the code."). Network panel empty. |
| [M3-no-matches.png](M3-no-matches.png) | 3 | Search `xyz837`: tab `(0)`, "0 of 8 loaded quotes match", "No matching quotes" with a Clear search button. Network panel empty. |
| [M3-clear-search.png](M3-clear-search.png) | 3 | Search box empty again, "Showing 8 of 8 loaded quotes", tab `(8)`, cards back. Network panel empty. |
| [M4-slow-refresh.png](M4-slow-refresh.png) | 4 | Throttling profile "Slow API Test". Three completed `GET quotes?page=1&size=20`, all `200`: 2.04 s, 10.02 s, 10.03 s, initiator `quotes-store.ts:134`. 8 cards, refresh icon top right. The requests are already complete here, so the spinning button is **not** visible. |
| [M4-refresh-success.png](M4-refresh-success.png) | 4 | Throttling "3G". Two `200` GETs: 21 ms (`quotes-store.ts:129`, page open) and 2.02 s (`quotes-store.ts:134`, refresh). "Showing 8 of 8". Requests complete; no in-flight frame. |
| [M5-refresh-failure.png](M5-refresh-failure.png) | 5 | Throttling Offline. Four failed GETs (42, 35, 40, 36 ms, `quotes-store.ts:134`). Banner: "Couldn't refresh quotes. Showing the last list loaded. Can't reach the Quotes API. Check that the backend is running, then try again." with Try again. "Showing 8 of 8", Ada Lovelace and Grace Hopper cards still visible. |
| [M5-refresh-recovery.png](M5-refresh-recovery.png) | 5 | Throttling "No throttling". The four failed rows plus one `GET ... 200`, 1.1 kB, 26 ms. Banner gone, "Showing 8 of 8", tab `(8)`. |
| [M6-initial-load-failure.png](M6-initial-load-failure.png) | 6 | DevTools "Request conditions": URL pattern `*://localhost:4200/api/quotes?page=1&size=20` set to Block ("4 affected"). Four `(blocked...)` GETs (`quotes-store.ts:129`). Full-page "Couldn't load quotes", "Can't reach the Quotes API...", Try again. Tab `(0)`. |
| [M6-retry-success.png](M6-retry-success.png) | 6 | Blocking switched off. Four blocked rows plus one `GET ... 200`, 1.1 kB, 21 ms, initiator `quotes-store.ts:134` (the retry). 8 cards, "Showing 8 of 8", tab `(8)`. |
| [M7-loading-skeleton.png](M7-loading-skeleton.png) | 7 | Blocking still on, three `(blocked...)` GETs so far. Six skeleton cards (2 columns x 3 rows) in place of the list, tab `(0)`. This is the loading state while a blocked request is being retried. It is **not** a slow successful first load. |
| [M8-before-navigation.png](M8-before-navigation.png) | 8 | Search `kavin` typed, "1 of 8 loaded quotes match", tab `(1)`. Network: one `GET quotes?page=1&size=20` 200, 19 ms. Blocking is off. |
| [M8-after-navigation.png](M8-after-navigation.png) | 8 | Signed in ("Sign out" shown). Search box still `kavin`, "1 of 8 loaded quotes match". Network rows in order: `GET quotes` 200 (32 ms), `POST login` 200, `GET quotes` 200 (44 ms), `GET 8` 200 (detail), `GET quotes` 200 (24 ms, `quotes-store.ts:129`). The detail page itself is not in the image. |
| [M9-create-refresh.png](M9-create-refresh.png) | 9 | Tab `Quotes Explorer (9)`, "Showing 9 of 9 loaded quotes", 9th card "Every small improvement in understanding today's code makes tomorrow's development easier." by Kavin. Network rows after login: `POST quotes` **201** (`quote-create.ts:246`), then `GET quotes?page=1&size=20` 200 (`quotes-store.ts:134`, 1.2 kB, 10 ms), then `GET 9` (detail) and another list GET. |
| [M9-updated-search.png](M9-updated-search.png) | 9 | Search `kavin` on the 9-quote list: tab `(2)`, "2 of 9 loaded quotes match", two Kavin cards. Same Network rows as above. |
| [M10-empty-api-response.png](M10-empty-api-response.png) | 10 | URL `localhost:4200/quotes?page=2&size=20`, tab `(0)`. Network: one `quotes?page=2&size=20`, Response tab `[]`. Page shows "No quotes yet. The API returned no quotes for this page." The HTTP status column is not visible in this image (Response tab open). |
| [M11-repeated-refresh.png](M11-repeated-refresh.png) | 11 | Throttling "Slow API Test". Three `GET quotes?page=1&size=20`, all `200`, 1.2 kB, **10.03 s** each, initiator `quotes-store.ts:134`. Waterfall bars are one after another, not overlapping. "Showing 9 of 9", tab `(9)`. |
| [M12-final-ui.png](M12-final-ui.png) | 12 | DevTools closed. Signed out ("Sign in"). Tab `Quotes Explorer (9)`, "Showing 9 of 9 loaded quotes", emerald header, white cards, tangerine quote marks. Cards 1 to 8 fully visible, the 9th partly cut by the viewport. |

## Things the screenshots do not show (not claimed)

* The refresh button **spinning** (M4) and the cards staying on screen **during** the request. Kavin observed this live;
  the saved images were taken after the requests finished.
* Any request being cancelled, or two requests in flight at once (M11 shows three sequential requests only).
* Scroll restoration and the absence of a skeleton on Back (M8).
* Search kept across a refresh (checklist M10), a double click on a disabled refresh button, `/quotes/abc`, sign out
  then deep link (checklist M11), a before/after visual comparison with Piece 1.
* Console contents. From M2 onward the DevTools header shows a red error counter (2, later 4 and 3 warnings). Its cause
  was not captured or investigated, so "no console errors" is **not** claimed.

The only screenshots made by the agent are under [../automated/](../automated/) and are labelled automated.
