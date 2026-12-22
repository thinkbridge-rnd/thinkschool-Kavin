# AGENT-OUTPUT: first implementation (Day 14 Piece 2, Signal Forms preview)

Output of the implementation phase, written **before** any independent review. Brief: [AGENT-BRIEF.md](AGENT-BRIEF.md).
Branch `day14-piece2`, baseline `141f126`. No commit, push or PR. Byte-exact copies of the sources are in
`evidence/original-output/` (checksums in `SHA256SUMS.txt`). The snapshot was taken after the development-time
fixes listed in section 4, because those were found by running the first version, not by a reviewer.

## 1. What was built

A second create-quote form written with **genuine** `@angular/forms/signals` (Angular 21.2.28 locked, preview API),
next to the untouched Reactive Forms form. A **Form version** radio group (Reactive Forms default, Signal Forms
(preview)) renders exactly one of them.

| File (under `Day13/piece1/quotes-ui/`) | Purpose |
|---|---|
| `src/app/quotes/quote-create-signal.ts/.html` | The Signal Forms component |
| `src/app/quotes/quote-signal-schema.ts` | `QuoteDraft` model + schema (`validate`, `readonly`) |
| `src/app/quotes/quote-form-messages.ts` | Wording shared by both versions (moved out of `quote-create.ts`) |
| `src/app/quotes/quote-create-host.ts/.html/.css` | Version selector, discard confirmation, busy lock |
| `src/app/quotes/quote-create.ts` (modified) | Uses the shared messages; adds `hasDraft` |
| `src/app/quotes/quotes-explorer.ts/.html` (modified) | `<app-quote-create>` becomes `<app-quote-create-host>` |
| `*.spec.ts` (3 new) and `e2e/signal-forms-*.mjs` (2 new) | Tests and browser scripts |

Reused unchanged: `QuotesService`, `AuthService`, `SignInForm`, `classifyCreateFailure`, `quote-validators.ts`
(`dotNetTrim`, `trimmedLength`, constants), `quote-create.css`.

## 2. Signal Forms APIs actually used (checked in the installed `.d.ts` and `.mjs`)

`form(model, schema)`, `FieldTree`, `FormField` (`[formField]`), `schema()`, `validate()`, `readonly()`,
`submit(form, {action, onInvalid})`, field state `value() touched() dirty() errors() invalid() submitting()`,
`reset(value)`, `focusBoundControl(options)`. Custom errors are plain `{ kind, message }` objects; server errors are
returned from the submit action as `{ kind, message, fieldTree }`.

## 3. Implementation notes

- **Model**: `signal<QuoteDraft>` holds the raw text. Trimming happens in the validators and when the request is built.
- **Validation**: one `validate()` rule per field reusing `trimmedLength` (the .NET whitespace set). The built-in
  `required()` / `maxLength()` are not used: they count untrimmed text.
- **Server 400**: the `submit` action returns field errors. They live in `errors()`, make the field `invalid()` (so
  the same rejected values are not re-sent) and disappear when that field's value changes. No hand-written clearing code.
- **Duplicate POST**: `submit()` ignores a second call while the first runs; fields become `readonly` through the schema.
- **Version switch**: radios are disabled while a request is open; with typed text an inline alert asks
  "Keep editing" (focused) or "Discard and switch".

## 4. Issues found while running the first version (all fixed before this snapshot)

1. `quoteForm` referenced itself in its initializer (TS7022). Fixed with an explicit `FieldTree<QuoteDraft>` type.
2. The selector sat outside any landmark: axe `region` (moderate). Wrapped in a labelled `<section>`.
3. A radio was re-checked even when the switch was allowed (Playwright `check()` caught it). Now only on blocked/ask paths.
4. **Browser-only, real**: after a successful submit made with focus in Author, Chrome fires `blur` while the control is
   removed. That blur ran after `reset()` and set `touched` again, so the reopened form showed a premature error.
   jsdom does not fire that blur, so unit tests could not see it. Fixed: close the panel first, reset after render.
5. Test-harness only: `fixture.whenStable()` does not wait for the async submit action; specs wait one macrotask.

**Observed in Piece 1, not changed here**: the Reactive form has the same blur-on-removal behaviour. Reproduced once with an ad-hoc
script that was not kept (submit with Enter in Author, reopen: one error shown); no evidence file exists for it. It is outside this piece's scope and is left for
the correction phase to decide.

## 5. Verification (details in `evidence/initial/VERIFICATION.md`)

| Check | Result | Kind |
|---|---|---|
| `ng test` (full, once) | 291 passed (239 before + 42 Signal + 10 host) | local, mocked HTTP, jsdom |
| `ng build` (production) | 0 warnings, initial 306.60 kB raw / 77.46 kB transfer (Piece 1: 249.63 / 66.23) | local |
| Signal browser run | 37 of 37, 0 axe violations in 6 states | mocked network, real Chrome, real keys |
| Piece 1 browser run (regression) | 53 of 53, 0 axe violations | mocked network, real Chrome |
| Signal real-backend run | 14 of 14 | **real** throwaway API |
