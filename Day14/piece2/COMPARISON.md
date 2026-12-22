# Reactive Forms vs Signal Forms (preview): what the two actual implementations show

Both versions are in `Day13/piece1/quotes-ui/src/app/quotes/`: `quote-create.*` (Reactive) and
`quote-create-signal.*` (Signal). Same wording, CSS, API calls and tests of behaviour. Angular 21.2.28.
Statements marked *(test)* were verified by a spec or browser run; the rest are read from the code.
Nothing here claims full parity: screen readers and other browsers were not tested.

| Topic | Reactive Forms (Piece 1) | Signal Forms (this piece) |
|---|---|---|
| Model | `NonNullableFormBuilder.group({...})`, a control tree that owns the value | `signal<QuoteDraft>` you own; `form(model, schema)` is a view over it |
| Template binding | `[formGroup]` + `formControlName="author"` (string key) | `[formField]="quoteForm.author"` (typed field, checked by the compiler) |
| Validators | `ValidatorFn` on each control, listed at creation | `validate(path, fn)` inside one `schema()`; kept in `quote-signal-schema.ts` |
| Trim awareness | custom `trimmedRequired` / `trimmedMaxLength` | custom `validate()` rule; built-in `required()`/`maxLength()` unusable (untrimmed) |
| Error object | `ValidationErrors` map, interpreted in the component | `{ kind, message }`; the message is built by the rule, the template just prints it |
| Reading state in signals | needs `controlView()` (24 lines) to bridge `control.events` to signals | `touched() dirty() errors() invalid()` are already signals |
| Pristine | `control.pristine` | `FieldState` has no `pristine`; use `!dirty()` (only the legacy interop type `CombinedControl` has it) *(types, state table)* |
| Dirty / touched | set by user input and blur *(browser state table)* | same transitions in real Chrome; clearing text keeps `dirty` true in both; model writes via `value.set()` keep touched/dirty *(test)* |
| Submit | `(ngSubmit)`, own `submitting` signal, own `submitAttempted`, own invalid check | `submit(form, {action, onInvalid})`: touches all fields, skips the action when invalid, ignores re-entry, exposes `submitting()` |
| Duplicate POST | manual guard in `submit()` | built in to `submit()`; also `readonly()` rule on the fields *(test)* |
| Server field errors | own `serverErrors` signal, merged into messages, cleared by `valueChanges` subscriptions, plus a "do not re-send rejected values" check | returned from the action as `{kind,message,fieldTree}`; lives in `errors()`, blocks re-send because the field is `invalid()`, cleared automatically when the value changes *(test, real Chrome)* |
| Reset | `form.reset()` + manual flags; since the review, run after the panel is removed | `reset({...EMPTY})` clears value, dirty and touched *(test)*; setting the value alone keeps touched and dirty *(test)* |
| Focus | `ElementRef` per field via `viewChild` | `field().focusBoundControl()`; no `ElementRef` needed for fields |
| Disabling while busy | `[readOnly]="submitting()"` in the template | `readonly(path, fn)` in the schema; the directive writes the attribute |
| ARIA | `aria-invalid`, `aria-describedby`, `aria-required` bound by hand | **also bound by hand**: the string `aria` does not occur in the installed `@angular/forms` 21.2.28 sources, so the directive adds no ARIA |
| Size (lines) | `quote-create.ts` 340 + `control-view.ts` 24 + html 128 = 492 | `quote-create-signal.ts` 282 + `quote-signal-schema.ts` 45 + html 123 = 450 (about 42 fewer, mostly hand-written state) |

## Where Signal Forms is simpler

- Server errors, re-entry protection and "touch everything on submit" come from `submit()` instead of component code.
- No bridge from forms events to signals, no `takeUntilDestroyed` subscriptions for clearing errors.
- The field tree is typed, so a wrong field name fails at compile time, not at runtime.
- About 42 fewer lines in total; the saving is hand-written state, the template is almost the same size.

## Where it is still rough (preview)

- Everything is `@experimental`; signatures can change in a minor release. Pin the version and re-check on upgrade.
- No pristine, no `aria-invalid`, no built-in trim-aware rules: those stay your code.
- `ValidationError` declares only `kind` and `message`. Extra properties (such as `max`, `actual`) compile when a rule
  returns them (checked with `tsc`), but are rejected on a literal annotated `ValidationError`, so consumers cannot rely
  on them from the type. The Signal rule carries the finished message instead of structured data.
- Timing is different: the submit action is async, so tests must wait for a macrotask (`whenStable()` alone is not enough).
- **A real browser-only trap**: `reset()` followed by removing a focused control lets Chrome's blur mark the field
  touched again (found only in real Chrome; jsdom hides it). The fix is to reset after the controls are removed.
  Reactive Forms had the same effect in Piece 1 (reproduced and corrected in the review, `REVIEW.md` F1): it is a DOM
  behaviour, not a Signal Forms defect.
- Fewer examples and community answers than Reactive Forms.

## Migration risks

- The two models differ (control tree vs plain object): shared validators written against `AbstractControl` do not
  transfer; the pure helpers (`trimmedLength`, `dotNetTrim`, messages) did, which is why they live in separate files.
- Interop with `ControlValueAccessor`-based widgets is not assessed here; this form uses only native inputs.
- Do not run a half-migrated form: switch whole forms, as this piece does with one selector.

## Meaningful comparison points for review

1. Server-error lifecycle (Reactive: three pieces of state; Signal: one `errors()` list).
2. What `submit()` removes from the component.
3. Reset semantics and the blur-on-removal trap.
4. What still needs hand-written accessibility code.

## Added after manual review

| Topic | Reactive Forms | Signal Forms (preview) |
|---|---|---|
| State while the form is read-only (submitting) | controls keep `dirty`, `touched`, `invalid`; `[readOnly]` is only a DOM attribute | `readonly()` makes the field non-interactive: `dirty()` and `touched()` read false and validation is skipped, so `invalid()` reads false; the root stays `touched=true`. Real Chrome, `evidence/review/submitting-state/` |
| Consequence | read state any time | read state before or after a submission, not during |
| Host prompt vs form reset | not form specific | both versions needed the prompt tied to the draft (manual-review defect M1) |

The `readonly()` side effect is documented framework behaviour of 21.2.28 (`isNonInteractive`), checked in
`_validation_errors-chunk.mjs`; it is a point where a Signal Forms developer must not assume Reactive Forms semantics.
