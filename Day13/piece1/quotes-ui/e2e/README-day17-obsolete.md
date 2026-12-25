# Obsolete Day 14 manual E2E scripts

Day 17 removed the Signal Forms preview and the "Form version" switcher (`app-quote-create-host`,
`app-quote-create-signal`). These manual scripts (not part of `ng test`, not run in CI) target
that removed UI and will fail if re-run. They are kept unchanged as historical Day 14 evidence:

- `signal-forms-browser.mjs`
- `signal-forms-real-backend.mjs`
- `signal-forms-review.mjs`
- `submitting-state.mjs`
- `stale-confirmation.mjs`

Still compatible with the Reactive Form: `browser-a11y.mjs`, `real-backend.mjs`,
`review-regressions.mjs`, `contrast-review.mjs`, `routing-browser.mjs`, `store-browser.mjs`.
Former known failure (since Day 16): `browser-a11y.mjs` "no keyboard trap" looked for an "Open quote"
*button*, but quote cards became links. Day 17 changed the selector to an `a` element. The script needs a
local API and Playwright and was not re-run in Day 17.
