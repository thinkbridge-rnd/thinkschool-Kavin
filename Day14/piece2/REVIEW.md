# REVIEW: independent review and corrections (Day 14 Piece 2)

Scope: the preserved first implementation (`evidence/original-output/`, 12 snapshots), then a review driven by the
reviewer's five targets. Development-time fixes (AGENT-OUTPUT.md section 4) are **not** repeated here as review findings.

## Attribution

| Item | Found by |
|---|---|
| Blur-on-removal after reset, Signal version | the implementing agent, during development (AGENT-OUTPUT.md 4.4) |
| Same effect in the Reactive version (F1 below) | noted by the agent as "observed, not changed"; **reproduced with permanent evidence and corrected in this review**, on the reviewer's request |
| COMPARISON.md inaccuracies (C1 to C4) | this review |

## Confirmed findings

### F1 (Medium, Reactive Forms): premature validation after a successful submit made with Enter in Author
Source: `quote-create.ts`, `onCreated()`.
- Cause: `form.reset()` ran while the focused Author control was still in the DOM. Removing the panel makes Chrome fire
  `blur`; the control marked itself touched after the reset. Reopening showed the required error and `aria-invalid=true`.
  jsdom does not fire that blur, so no unit test could see it.
- Before (real Chrome, `evidence/review/before-correction/`): the reopened Reactive form had Author `touched=true`, one
  visible error and `aria-invalid="true"`. The Signal version passed the same script.
- Fix (one line plus a comment):

```ts
// before
this.form.reset();
// after
afterNextRender(() => this.form.reset(), { injector: this.injector });
```

- After (`evidence/review/after-correction/`): both versions reopen with blank values, `dirty=false`, `touched=false`, no
  error, `aria-invalid=false` and focus on Author. All 76 existing Reactive specs still pass; no spec was edited.
- Permanent regression evidence is the browser script `e2e/signal-forms-review.mjs`, section A. A jsdom test is not
  possible because jsdom does not emit the removal blur.
- Piece 1 evidence is unchanged. Piece 1's own 53 browser checks do not cover Enter in Author, which is why they passed.

### Corrections to COMPARISON.md (documentation defects, no code change)
- **C1 custom errors**: it said the type blocks extra error properties. Checked with `tsc`: extra properties compile when
  returned from a `validate()` rule and fail only on a literal annotated `ValidationError`. Reworded.
- **C2 pristine**: `FieldState` has no `pristine`; the property exists only on the legacy interop type. Stated precisely.
- **C3 ARIA**: it said only "no aria-invalid binding found". Verified wider: the string `aria` does not occur in the
  installed `@angular/forms` 21.2.28 `fesm2022` sources, so no ARIA is added automatically.
- **C4 reset and size**: "setting the value alone keeps touched" was unverified; it now has two specs. Line counts were
  recomputed (492 vs 450 including helper files, not "55 shorter").

## Targets checked and not reproduced as defects

| Target | Result (real Chrome, mocked API) |
|---|---|
| 2. Signal field state | all transitions as expected; table below |
| 3. Switching in both directions: draft, Keep editing, Discard, collapsed draft, failed-submit draft, active submission, keyboard radio and cancellation | no data loss, always exactly one form, no stale errors, radio always matches the visible form (`after-correction/results.json`, section C) |
| 4. Server 400 on Author | unchanged resubmit sends nothing; editing only Text keeps the Author error associated (`aria-describedby` first id, `aria-invalid=true`, error kind `server`); Author is not re-sent; correcting Author clears the error and the POST succeeds with exactly `{author,text}`; 500 and network failure each allow an intentional retry, one POST each, no automatic retry |
| 5. Code review of `quote-create-signal.ts/.html`, `quote-signal-schema.ts`, host | genuine `form()`, `validate()`, `readonly()`, `submit()`, `[formField]`; validators use `trimmedLength` (the .NET whitespace set) and never truncate; server errors mapped with `fieldTree`; reset after removal; every `aria-describedby` id resolves; 401 expires the session and keeps the draft. No defect confirmed |
| Mobile (375px) visual check | `after-correction/mobile-selector-confirm.png`: options wrap to two rows, prompt buttons stack, no horizontal scroll, labels 44px and buttons 43px tall. The old `08-mobile-signal-invalid.png` is scrolled past the selector, so this screenshot was taken |

Cosmetic observations, not changed: on narrow screens the legend and first option share a row while the second wraps;
the "Showing the ... form." text stays on screen while the prompt is open.

## Signal Forms field state in real Chrome (values read from the component with `ng.getComponent()`, T/F)

`!dirty` is the pristine equivalent. Field state is per field; form state is the root `quoteForm()`.

| Step | Author dirty / !dirty / touched / invalid | Text dirty / !dirty / touched / invalid | Form dirty / touched / invalid | Errors shown |
|---|---|---|---|---|
| 1 fresh form (panel collapsed) | F / T / F / T | F / T / F / T | F / F / T | 0 |
| 2 opened, Author focused, not edited | F / T / F / T | F / T / F / T | F / F / T | 0 |
| 3 blur Author without editing | F / T / T / T | F / T / F / T | F / T / T | 1 |
| 4 type valid text in Author | T / F / T / F | F / T / F / T | T / T / T | 0 |
| 5 blur Author after editing | T / F / T / F | F / T / F / T | T / T / T | 0 |
| 6 clear the Author text | T / F / T / T | F / T / T / T | T / T / T | 2 |
| 7 invalid submission (both empty) | T / F / T / T | F / T / T / T | T / T / T | 2 |
| 8 failed submission (500), draft kept | T / F / T / F | T / F / T / F | T / T / F | 0 |
| 9 successful submit, reset, reopened | F / T / F / T | F / T / F / T | F / F / T | 0 |
| 10 cancel after typing, reopened | F / T / F / T | F / T / F / T | F / F / T | 0 |

- Field vs form: the form is `dirty` or `touched` as soon as any field is (steps 3 to 5). Form `invalid` is true from the
  start because the empty fields are invalid, even though no error is shown: **invalid is not the same as visible**.
  Errors show only after `touched`, so steps 1 and 2 show none.
- Step 3 clicks the heading so focus goes nowhere; with Tab, focus would enter Text and a later move would touch it. In
  step 6 Text is touched only because focus left it when Author was refocused.
- Step 6: clearing text does not make a field pristine again (`dirty` stays true); only `reset()` does (steps 9 and 10).
- Step 8: a 500 is not a field error, so the form is valid again and the draft is kept.
- The first run of this script had a wrong expectation in step 5 (my script touched Text by moving focus). It was a script
  defect, not an app defect; the first output is kept as `before-correction/first-run-with-script-defect-B5.txt`.

## Contract-change impact

| Change | Effect on this code | Caught where |
|---|---|---|
| Rename a field (for example `text` to `body`) | edit `CreateQuoteRequest`, `QuoteField`, `FIELDS` in `quote-api-errors.ts`, the Reactive `group()`, `QuoteDraft` and both templates. Signal: `quoteForm.text` fails to compile. Reactive: `formControlName="text"` is a string, found only by a spec or at runtime. An unknown key in a server 400 is dropped, so the user sees the generic form message, not a field error | compiler (Signal), tests (Reactive) |
| New required field | nothing sends it until model, schema, both templates, request type and validators are extended; the server then answers 400 and the UI shows only the generic message because the key is unknown | server 400 |
| Tightened length (for example author 100) | change `MAX_AUTHOR_LENGTH` once in `quote-validators.ts`; both versions and their messages follow. If the server changes first, a value of 101 to 200 gets a 400 and the existing field-error path shows it (Author 400 path tested in both mocked runs) | one constant; server 400 path |
| Loosened length | the client keeps blocking values the server accepts until the constant changes | constant |
| Changed whitespace rule | `DOTNET_WHITESPACE` in `quote-validators.ts` is the single place; the real-backend script re-checks six cases | real-backend script |

## Remaining limitations

- Real API: 403, 500, 503, network failure and a server 400 through the UI were checked only against the mocked API.
- The Piece 1 real-backend script (37 checks) was not re-run after F1 (one `afterNextRender` in the Reactive success path).
  The Signal real-backend run (14 checks) was not re-run: the Signal component did not change in this review.
- No screen reader, no browser other than Chrome. The state reads need the dev server (`ng.getComponent`).
- Signal Forms is a preview API: re-verify on every Angular upgrade.

---

# Manual-review round (your own testing) and corrections

## Attribution

| Item | Found by |
|---|---|
| **M1 stale "Discard and switch" confirmation** after a successful create | **your manual review** (not found by the agent or by the automated checks) |
| Submitting-state values (author `dirty=false touched=false invalid=false`, form `touched=true`) | your manual Console observation; explained here, not a defect |

## Manual screenshot inventory, first six (`evidence/manual/`, taken before the correction; `01` to `03` later cropped by Kavin for privacy)

| File | Shows | Readable | Notes |
|---|---|---|---|
| `01-form-selector.png` | Form version radio group (Signal Forms selected), empty list, "Showing the Signal Forms (preview) form." | yes | selector evidence |
| `02-pristine-dirty-touched.png` | Console `checkQuoteState()` twice: fresh `dirty=F pristine=T touched=F invalid=T`; then Author typed `dirty=T touched=T invalid=F`, Text blurred (`dirty=F touched=T invalid=T`) with its required error shown | yes | pristine, dirty, touched; also the sign-in card partly visible (password field empty) |
| `03-valid-submit-reset.png` | three Console tables: after typing; after both fields valid; after "Quote created." reset to all `dirty=F touched=F` | yes | valid submission and reset; list shows the new quote |
| `04-draft-protection.png` | discard prompt with both fields filled, "Keep editing" / "Discard and switch" | yes | draft protection |
| `05-failed-submit.png` | `POST ... net::ERR_INTERNET_DISCONNECTED` in the Console, "Can't reach the Quotes API. ... Your text is still here" alert, draft kept, prompt still shown | yes | failed offline submission |
| `06-submitting-state.png` | monitor snippet output with `submitting=true` (Author `dirty=F pristine=T touched=F invalid=F`) and the pending prompt plus "Quote created." together | yes | submitting signal **and** the stale prompt (M1) in one picture |

The file was later renamed by Kavin from `06-submitting-stat.png` to `06-submitting-state.png`; its SHA-256 is identical to the earlier one.

## Privacy findings

- **Before cropping** (first review): no credentials, tokens or cookies visible, but `01`, `02` and `03` showed unrelated browser
  tabs, and `03` also showed the Windows taskbar (weather, date and time, apps, notification counts).
- **After cropping** (done by Kavin; I did not edit any screenshot): `01`, `02` and `03` were re-inspected. Tab titles and the
  taskbar are gone; `04` to `08` were already clean. All eight are readable. What remains in the toolbar is the browser
  profile avatar and extension icons (small, unlabelled), the DevTools and the page. No credentials, tokens, personal
  paths or other personal information are visible. Contents of `04` to `08` are byte-identical to before.

## M1 stale confirmation: defect, root cause, correction

- **Reproduction** (your steps, real Chrome, mocked API): Signal Forms, valid Author and Text, attempt to switch (prompt
  pending), offline submit (fails, prompt correctly stays), restore, submit: the quote is created and the form closes, but
  "Discard and switch" stays visible. The same happens with the Reactive form, and with Cancel.
  Before: `evidence/review/stale-confirmation/before/` (10 of 14 checks, 4 FAIL: success and Cancel, both versions).
- **Root cause**: `QuoteCreateHost.pendingVersion` is separate state; nothing tied the prompt to the draft it protects.
  The forms close and reset themselves, and the host never learned the draft was gone.
- **Correction** (`quote-create-host.ts`, one effect, no change to either form):

```ts
constructor() {
  effect(() => {
    if (this.pendingVersion() !== null && !this.hasDraft()) {
      this.pendingVersion.set(null);   // prompt is obsolete; stay on the current version
    }
  });
}
```
- **After**: `evidence/review/stale-confirmation/after/`, 14 of 14. Success and Cancel clear the prompt; the version never
  switches; exactly one successful POST; a failed submit keeps both the draft and the (still valid) prompt.
- **Regression tests** (`quote-create-host.spec.ts`, 10 new, each for both versions): success after a failed submit clears
  the prompt and stays on the same version with no extra POST; Cancel clears it; failure keeps draft and prompt; Keep
  editing keeps both values; Discard and switch shows only the other form. Mutation check: with the effect disabled, 4 of
  these fail (success and Cancel, both versions); restored afterwards.

## Submitting state: explanation (no code change)

Your values: Author `dirty=false touched=false invalid=false submitting=true`; whole form `dirty=false touched=true
invalid=false submitting=true`. Reproduced exactly in real Chrome (`evidence/review/submitting-state/`, 5 of 5):

| Moment | Author readonly / dirty / touched / invalid | Form dirty / touched / invalid |
|---|---|---|
| before submit | F / T / T / F | T / T / F |
| **while submitting** | **T** / F / F / F | F / **T** / F |
| after a 503 | F / T / T / F | T / T / F |

Cause, from the installed `@angular/forms` 21.2.28 (`_validation_errors-chunk.mjs`):
- `nodeState.dirty` and `touched` are `self && !isNonInteractive()`, and `isNonInteractive = hidden || disabled || readonly`.
- `validationState.shouldSkipValidation = hidden || disabled || readonly`, so a readonly field has no errors and `invalid()=false`.
- The schema's `readonly(path, isSubmitting)` rule makes both fields readonly while the request runs, so their own
  `dirty`, `touched` and `invalid` read false. The root is not readonly: `submit()` marks it touched (`touched=true`), but
  it has no dirty state of its own and its children report false (`dirty=false`), and `invalid=false` because child
  errors are skipped.
- Nothing was lost or reset: the values are unchanged, and when the lock lifts after the failed request the real state returns.
- Not a reset-timing effect (the reset runs only after success, and the form is closed by then) and not the submission
  lifecycle itself. Reactive Forms differs: its controls stay `dirty` and `touched` and its `[readOnly]` attribute does not
  touch form state. This is framework behaviour and was deliberately not changed.
- Consequence to remember: do not read `dirty()` or `invalid()` while `submitting()` is true; read them before or after.

## Updated numbers

Tests 239 before Piece 2, 303 now (+42 Signal, +10 host in the first pass; +2 reset semantics; +10 stale prompt). No
existing spec edited or weakened.

---

# Manual verification after the correction (Kavin, 2 screenshots)

Done by hand on the dev servers, real backend on 5733 (a throwaway instance), Signal Forms selected, DevTools Network tab.
This is **manual** evidence; it is separate from the automated runs.

| File | What it shows | Checked |
|---|---|---|
| `07-failed-submit-after-fix.png` | Network set to **Offline**: `quotes` POST status `(failed)`, "Can't reach the Quotes API ... Your text is still here" alert; Author and Quote text preserved (5 and 81 characters); discard prompt still shown **while the draft exists**; list still **2 of 2** quotes; Submit button focused | readable; no credentials |
| `08-stale-confirmation-fixed.png` | Network "No throttling": `quotes` POST **201**, `quotes?page=1&size=20` **200**, list **3 of 3**, "Quote created.", Create Quote focused, form **closed**, **no** discard prompt, **Signal Forms still selected** | readable; no credentials |

Conclusion, limited to these two screenshots and the preceding automated runs: after the correction, an offline failure
keeps the draft and the prompt (the draft still needs protecting), and a successful retry removes the prompt without
switching versions. The two screenshots show the Signal version only; the Reactive version is covered by the automated
`stale-confirmation` run (14 of 14) and by the host specs, not by a manual screenshot.

## Evidence classes (what proves what)

| Class | Evidence |
|---|---|
| Original agent output (preserved, unedited) | `AGENT-BRIEF.md`, `AGENT-OUTPUT.md`, `evidence/original-output/` (12 snapshots) |
| Agent-found during development | AGENT-OUTPUT.md section 4 |
| Independent review findings | F1 (Reactive reset after blur), C1 to C4 (COMPARISON.md corrections) |
| **Found by Kavin's manual review** | **M1: stale "Discard and switch" prompt** (and the submitting-state question S1) |
| Automated, mocked | `ng test` 303; browser runs: Signal 37, Piece 1 53, review 52, stale confirmation 10 of 14 before and **14 of 14 after**, submitting state 5 |
| Real API | Signal against a throwaway API, 14 of 14 (first pass, reused); Piece 1, 37 of 37 (reused). The manual screenshots `07` and `08` also used the real backend on 5733 |
| Manual | `evidence/manual/` 8 screenshots |

## Snapshot integrity: line endings (found while preparing the final commit)

- Finding: with `core.autocrlf=true`, Git had converted the CRLF line endings of 5 of the 12 preserved snapshots to LF in the
  commit pushed on PR #62 (the signal browser script, the host `.ts` and `.html`, the signal component `.ts` and `.html`). Those 5
  blobs no longer matched `SHA256SUMS.txt`, and a fresh clone on Windows also checked out `SHA256SUMS.txt` with CRLF, so
  verification failed (0 of 12). The files in the working folder were always correct (12 of 12).
- Fix: a scoped `.gitattributes` in `evidence/original-output/` (`* -text`) and the 5 snapshots re-added so Git stores the
  exact bytes. Nothing outside that folder was changed; the snapshot bytes were not edited.
- Result: committed blobs 12 of 12 match; a fresh checkout verifies 12 of 12 (see VERIFICATION.md).
- Not changed: Piece 1's `original-output` was not touched. If it has the same issue, that is a separate decision.
