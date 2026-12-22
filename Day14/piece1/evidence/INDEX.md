# Evidence index (Day 14 Piece 1)

Kind: **manual** = done by Kavin in a real browser against the real API; **automated** = script or test run by Claude;
**mocked** = API faked (browser network layer or `HttpTestingController`); **real** = unmodified Week 1 API (throwaway instance).

| Folder / file | What it is | Kind |
|---|---|---|
| `original-output/` + `SHA256SUMS.txt` | Byte-for-byte snapshots of the first generated implementation (21 files). Never edited. | original |
| `initial/`, `browser-mocked/`, `real-backend/`, `mutation-checks.json`, `contrast-ratios.txt` | Results of the first generation run (before review). | automated; mocked or real as named |
| `review/before/`, `review/before-items-2-5/` | Geometry (item 1) and items 2 to 5 **before** the fixes (failing). | automated, mocked |
| `review/after/` | Same script **after** the fixes (16 of 16) plus geometry and success screenshots. | automated, mocked |
| `review/browser-mocked/` | Keyboard and axe run after the fixes (53 of 53, 0 axe violations). | automated, mocked |
| `review/real-backend/`, `review/real-backend-run.txt` | Real API contract and UI create, after the fixes (37 of 37). | automated, **real** |
| `review/contrast-sampling.json` | Rendered-pixel contrast sampling of axe "needs review" items. | automated |
| `review/unit-tests-output.txt`, `review/build-output.txt` | Final Angular suite (239) and production build. | automated |
| `manual/*.png` | 14 manual screenshots (below). | **manual**, real API |

## Manual screenshots (actual files)

| File | Shows |
|---|---|
| `01-initial-form.png` | Form opened, signed out: sign-in panel, empty Author focused (renamed from `01 — Initial form.png`) |
| `02-empty-submit.png` | Empty submit: required errors |
| `03-whitespace-validation.png` | Whitespace-only input rejected |
| `04-author-limit.png` | Author 201 characters: "1 too many" |
| `05-quote-text-limit.png` | Quote text 1001 characters: "1 too many" |
| `06-keyboard-focus.png` | Keyboard focus and required error |
| `07-valid-form.png` | Valid draft, signed out; button reads "Submit quote" |
| `08-submitting.png` | "Creating…" state, DevTools Network open |
| `09-success.png` | "Quote created." and the new card |
| `10-api-response.png` | Network panel: POST 201, GET `?page=1&size=20` 200; list of 3 |
| `11-network-error.png` | Offline throttling: error banner, no auto-retry |
| `11b-error-recovery.png` | Recovery after the error: 201 then list reload |
| `12-session-expired.png` | 401: session-expired notice, sign-in shown, draft kept |
| `13-accessibility-verification.png` | DevTools console probe: 4 `article`, 2 `form`, fields with valid `aria-describedby` |

Only 14 files exist (01 to 13 plus 11b). The plan listed 15 scenarios, so one scenario has no screenshot. It is not claimed here.

Privacy review (after Kavin cropped the browser tab strip by hand; the screenshots were not edited by Claude): all 14 files are legible and none shows an
email, password, token or Authorization header. Remaining incidental content: the address bar (`localhost:4312`), browser profile and extension
icons, DevTools panels in 08, 10, 11, 11b and 13 (request names only, no headers), and the Windows taskbar, clock and a notification badge in 08 and 13.
