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
Known pre-existing failure (since Day 16, not caused by Day 17): `browser-a11y.mjs` check
"no keyboard trap" looks for an "Open quote" *button*, but quote cards became links.
