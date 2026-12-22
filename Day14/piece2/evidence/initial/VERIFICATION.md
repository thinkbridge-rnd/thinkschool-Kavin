# Initial verification (before independent review)

Labels: **mocked** = API faked; **real** = unmodified API, throwaway instance (temp SQLite, random key and account,
own port 5733, stopped afterwards). Servers on 4312/5199 were not touched (dev servers used 4733/4734).

| Command | Result | Kind |
|---|---|---|
| `npx ng test --watch=false` | 8 files, **291 passed**, 0 failed (10.5 s) | mocked, jsdom |
| `npx ng build` | success, 0 warnings, no budget change | local |
| `node e2e/signal-forms-browser.mjs http://127.0.0.1:4733 <out>` | **37/37**; axe 0 violations outside the Day 13 hero | mocked, real keyboard |
| `node e2e/browser-a11y.mjs http://127.0.0.1:4733 <out>` (Piece 1 script, unchanged) | **53/53**, 0 axe violations | mocked, real keyboard |
| `node e2e/signal-forms-real-backend.mjs http://127.0.0.1:4734 http://127.0.0.1:5733 <out>` | **14/14** | real |

Test counts: before 239 (79 Day 13 + 160 Piece 1). Added 42 (`quote-create-signal.spec.ts`) and 10
(`quote-create-host.spec.ts`). No existing spec file was edited and none was weakened.

Not covered: real 403/500/503/network against the real API (mocked only), a real server 400 through the UI (client
rules mirror the server, so valid input never gets one; the mapping uses bodies shaped like the captured real 400),
screen readers, other browsers.

Screenshots: `browser-mocked/` (8) and `real-backend/` (2). Browser and real runs write `results.json` and `run-output.txt`.
