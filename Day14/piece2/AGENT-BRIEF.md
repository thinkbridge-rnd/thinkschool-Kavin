# Day14 Piece2 — Signal Forms preview implementation (agent brief)

Saved verbatim from the assessment prompt (formatting only normalised).

/thinkschool-engineer

Day14 Piece2 — Signal Forms preview implementation.

Save this implementation brief faithfully as:
Day14/piece2/AGENT-BRIEF.md

Use Sonnet for implementation.
Haiku only for beneficial targeted reads.
Opus only for unresolved complex correctness issues.
No repeated repository audit or unnecessary subagents.

Branch: day14-piece2
Baseline: 141f126
App: Day13/piece1/quotes-ui/

Run npm ci using the existing lockfile.
No Angular upgrades or unnecessary dependencies.

## OBJECTIVE

Rebuild my existing Piece1 create-quote form using
genuine Angular 21.2.28 Signal Forms preview APIs.

Preserve the existing Reactive Forms implementation
and all previous functionality.

Add a small accessible Form version selector:
- Reactive Forms (default)
- Signal Forms (preview)

Render only the selected quote form.
Prevent accidental draft loss when switching versions.
Prevent unsafe switching during active submission.

Keep the existing emerald, white and tangerine design,
responsive layout and accessible keyboard interaction.

## REAL API CONTRACT

POST /api/quotes

```json
{
  "author": "Kavin",
  "text": "Learning becomes meaningful through practice."
}
```

- Exactly author and text.
- Both required after .NET-compatible trimming.
- Author 1–200 UTF-16 code units.
- Text 1–1000 UTF-16 code units.
- Reject empty and whitespace-only values.
- Authentication with quotes.edit permission.
- Success 201 with id, author and text.

Reuse existing QuotesService, AuthService, SignInForm,
error classification, styling and trimming utilities.

No backend changes or invented request fields.

## IMPLEMENTATION

Create sibling QuoteCreateSignal component and template.

Use @angular/forms/signals:
- Writable signal model.
- form() field tree.
- FormField and [formField].
- Genuine Signal Forms validation schema.
- dirty(), touched(), errors(), invalid().
- Pristine equivalent using !dirty().
- Preview submission and submitting state APIs.
- Correct reset behaviour.

Verify the installed type declarations for custom
validation errors and submit results before using them.
Do not guess experimental API signatures.

Do not wrap Reactive Forms and label them Signal Forms.

Use trim-aware validation matching the real backend.
Do not truncate valid padded inputs.

Preserve:
- Associated labels.
- aria-invalid and aria-describedby.
- Accessible validation messages and counters.
- First invalid field focus after errors render.
- Sticky navigation focus visibility fix.
- No premature validation errors.
- Accessible loading and success feedback.
- Duplicate submission prevention.
- Draft preservation after failed requests.
- Server field errors until relevant correction.
- Intentional retry after transient failures.
- Authentication and session expiry handling.
- Existing list refresh and created quote feedback.

## TEST AND VERIFY

Use existing test infrastructure.

Cover:
- Initial pristine and untouched state.
- Focus without editing.
- Dirty after actual user input.
- Touched after blur.
- Empty submission and validation display.
- Whitespace including .NET-specific edge cases.
- Author 1, 200, 201.
- Text 1, 1000, 1001.
- Padded boundary values and emoji.
- Correct HTTP payload.
- Successful submission and full reset.
- Cancel and reopen state.
- Failed 400 field errors and correction.
- 401, 403, 500, 503 and network failures.
- No duplicate POST.
- Keyboard focus and ARIA references.
- Form-version switching and draft safety.
- Existing Reactive Forms regression.

Use real browser interaction for state transitions,
not only programmatic model updates.

Run targeted tests during development.
Run full Angular tests and production build once
at final verification.

Reuse existing browser infrastructure for keyboard,
axe and real API checks where practical.

Use isolated free ports without stopping existing
servers on 4312 and 5199.

Keep mocked and real results clearly separated.

## ORIGINAL OUTPUT AND EVIDENCE

Preserve the first coherent generated implementation
before independent review under:

Day14/piece2/evidence/original-output/

Include component, template, validators and relevant
integration changes with checksums.

Create:
- AGENT-OUTPUT.md
- Initial verification evidence
- COMPARISON.md

Comparison must be based on the actual two versions:
- Model and template binding.
- Validation.
- Dirty, touched and pristine state.
- Submission and reset.
- Server errors.
- Accessibility.
- Code complexity and preview limitations.

Identify where Signal Forms is simpler and where
it is still rough. Avoid unverified parity claims.

Do not manufacture defects or fictional review findings.

Do not modify Piece1 evidence or original snapshots.
No unrelated refactoring, budget increases, weakened
tests, commits, pushes, PRs or merges.

## FINAL REPORT

Return only:
- Files created and modified.
- Signal Forms APIs actually used.
- Implementation summary.
- State-transition verification results.
- Test counts, build and accessibility results.
- Real versus mocked API evidence.
- Preview API limitations and known issues.
- Original snapshot paths.
- Pending manual verification.

Keep output under 400 words unless repository rules
require more. No raw logs or full source dumps.

Stop before the independent correction phase.
