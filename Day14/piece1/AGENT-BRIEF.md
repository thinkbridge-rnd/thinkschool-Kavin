Proceed with Thinkschool Day 14 — Piece 1:
Reactive Forms + Accessibility.

I have reviewed your read-only audit.

This is the original implementation brief for my assessment.
Save this brief faithfully in:

Day14/piece1/AGENT-BRIEF.md

Do not replace it later with a retrospective description.

==================================================
1. WORKSPACE AND AUTHORIZATION
==================================================

Continue in the existing worktree:

C:\Users\Kavin\thinkschool-Kavin-day14-piece1

Current branch:

day14-piece1

Expected baseline:

eb8e4c4

Keep this branch name.

Do not switch branches, rename branches, delete worktrees,
modify other worktrees or update local main.

Confirm the current branch and working directory before
making changes.

You are authorized to:

- Run npm ci in the existing Angular application.
- Install axe-core as a compatible development dependency.
- Install a compatible browser testing development dependency
  if necessary for genuine browser accessibility verification.
- Create the Day14/piece1 assessment documentation directory.
- Modify the existing Angular application as required.
- Run local builds and automated tests.
- Start isolated local development servers on free ports
  if required, without stopping existing processes.

Do not:

- Commit.
- Push.
- Create a PR.
- Merge.
- Delete branches or worktrees.
- Modify the backend implementation.
- Disable or weaken authentication.
- Change existing backend validation rules.
- Run npm audit fix --force.
- Upgrade unrelated dependencies.
- Increase existing build budgets.
- Modify unrelated assessments.

==================================================
2. ASSESSMENT OBJECTIVE
==================================================

Extend my existing Day 13 Angular 21 Quotes Explorer
application with an accessible reactive create-a-quote form
connected to my real Week 1 ASP.NET Core Quotes API.

Existing application:

Day13/piece1/quotes-ui/

Reuse the existing application, service, models, design
system and standalone architecture.

Do not create a second Angular application.

The assessment requires:

- Reactive form.
- Validators matching the actual backend contract.
- Accessible validation errors.
- Associated labels.
- aria-invalid.
- aria-describedby.
- Complete keyboard operation.
- First invalid field focus on submission.
- Empty, invalid, submitting and server-error states.
- Keyboard and axe accessibility verification.
- Original AI-generated component and template preserved
  for subsequent independent review.

==================================================
3. VERIFIED BACKEND CONTRACT
==================================================

Use the audit findings and verify the relevant source
before implementation.

Endpoint:

POST /api/quotes

Content-Type: application/json

Request body:

{
  "author": "Kavin",
  "text": "Small improvements lead to big results."
}

The request contains exactly two application fields:

- author: string
- text: string

Do not introduce:

- id
- ownerId
- createdAt
- category
- tags
- isDeleted
- Any other invented request field

Backend validation:

Author:

- Required.
- Reject null, empty and whitespace-only values.
- Minimum length 1 after trimming.
- Maximum length 200 after trimming.

Text:

- Required.
- Reject null, empty and whitespace-only values.
- Minimum length 1 after trimming.
- Maximum length 1000 after trimming.

The backend trims both fields before validating and stores
the trimmed values.

Length is measured in UTF-16 code units.

Implement reusable, trim-aware validation that matches the
backend behaviour.

Do not rely solely on Validators.required or raw
Validators.maxLength.

Ensure native HTML maxlength attributes do not prevent
otherwise valid padded input from being entered.

Account for the .NET and JavaScript whitespace differences
identified during the audit, or document any remaining
difference accurately.

Successful response:

201 Created

{
  "id": 13,
  "author": "Kavin",
  "text": "Small improvements lead to big results."
}

Location:

/api/quotes/{id}

Validation failure:

400 ValidationProblem

{
  "errors": {
    "author": ["Author is required."],
    "text": ["Text is required."]
  }
}

Support multiple field errors.

Other failures:

401 - missing, expired or invalid authentication.
403 - insufficient permission or unresolved owner.
500 - internal server error.
503 - temporarily unavailable.
Network failure - connection unavailable.

The API has no idempotency protection.

Prevent duplicate submissions while a request is active.
Do not automatically retry a failed POST.

==================================================
4. AUTHENTICATION INTEGRATION
==================================================

The existing GET endpoints are anonymous, but quote
creation requires authentication.

The existing backend uses:

POST /api/auth/login

Request:

{
  "email": "...",
  "password": "..."
}

Response includes:

- access_token
- refresh_token
- expires_in

The quote creation policy is:

can-edit-quotes

Required claim:

permission = quotes.edit

Implement a minimal accessible sign-in mechanism sufficient
to demonstrate authenticated quote creation using the real
existing API.

Keep authentication changes tightly scoped.

Requirements:

- Use the existing backend login endpoint.
- Keep the access token in memory only.
- Do not store credentials or tokens in source code,
  localStorage, sessionStorage, documentation or logs.
- Do not persist or use the refresh token for this piece.
- Attach the bearer token only to the intended trusted
  API requests.
- Never send the bearer token to an external origin.
- Preserve anonymous list and detail functionality.
- Handle session expiry gracefully.
- Preserve the user's quote draft when reauthentication
  is needed.
- Provide a simple sign-out action.
- Never hardcode a development account.
- Do not print or inspect User Secrets values.
- Do not change backend authentication or authorization.
- Do not introduce fake authentication into production code.

Keep the login interface separate from the quote request
contract.

If a real development account is unavailable, clearly
report the blocker and continue independent implementation
and mocked verification.

Do not claim successful real authentication without evidence.

==================================================
5. ANGULAR IMPLEMENTATION
==================================================

Use:

- Angular 21 standalone components.
- Typed Reactive Forms.
- ReactiveFormsModule.
- Non-nullable form controls.
- Strongly typed request and response models.
- inject() dependency injection.
- Signals for appropriate UI state.
- computed() for derived signal state where useful.
- Angular's modern @if and @for control flow.
- Zoneless-compatible state updates.
- Existing HttpClient configuration.
- Existing Angular proxy configuration.
- Existing coding conventions.
- Appropriate subscription cleanup.

No any types.
No NgModules.
No unnecessary state management libraries.
No unrelated refactoring.

Do not introduce experimental Signal Forms solely to
satisfy the learning objective.

Explain briefly in the documentation how standard Reactive
Forms and Signal Forms differ.

Make sure any derived signals depending on reactive form
values or status update correctly in zoneless mode.

Do not assume that reading a normal FormControl property
inside computed() creates a reactive dependency.

==================================================
6. USER INTERFACE AND DESIGN
==================================================

Maintain the premium minimal appearance of my Day 13
Quotes Explorer.

Preserve the existing visual identity:

- Emerald as the dominant colour.
- White and neutral surfaces.
- Tangerine for accents.
- Existing typography and spacing tokens.
- Subtle, smooth Apple-inspired transitions.
- Clean and uncluttered layout.
- Responsive desktop and mobile appearance.

Add a clearly visible Create Quote button to the existing
Quotes Explorer.

Prefer an accessible expandable inline form or card that
fits naturally into the existing interface.

Include:

- Create Quote heading.
- Author label and input.
- Quote Text label and textarea.
- Helpful instructions.
- Character counters reflecting trimmed length.
- Inline validation messages.
- Create Quote submit button.
- Cancel button.
- Submitting feedback.
- Successful creation feedback.
- Accessible server-error feedback.

Use a dedicated component stylesheet.

Keep existing component style and production build budgets.

Do not redesign the entire application.

Preserve the existing quote list, search, detail panel,
loading state, stale-response protection and error handling.

Respect prefers-reduced-motion.

==================================================
7. ACCESSIBILITY REQUIREMENTS
==================================================

Implement semantic HTML and keyboard-first interaction.

Every input must have:

- A visible associated label.
- A unique id.
- A matching label for attribute.
- Appropriate required semantics.
- A meaningful accessible name.
- Correct aria-invalid state.
- Correct aria-describedby relationships.

Ensure every aria-describedby reference points to an
existing element when present.

Connect inputs to their relevant instructions and error
messages.

Validation messages must explain the problem and how to
correct it.

Do not display errors prematurely when the form first opens.

Show validation errors after a field is touched or after
an attempted submission.

On invalid submission:

- Prevent the HTTP request.
- Mark relevant controls as touched.
- Render the validation messages.
- Move keyboard focus to the first invalid input.
- Ensure the error description is available when focus moves.

The submit button must remain operable when the form is
invalid so the invalid-submit behaviour can be exercised.

Prevent duplicate submissions while submitting.

Keyboard requirements:

- Logical Tab order.
- Logical Shift+Tab order.
- Enter submits from an appropriate single-line field.
- Enter inside the textarea inserts a new line.
- Space and Enter activate buttons.
- No keyboard trap.
- Visible focus indicators.
- Sensible focus when opening and closing the form.
- Return focus to the Create Quote trigger on cancellation
  where appropriate.

Use appropriate accessible status announcements for:

- Submitting.
- Successful creation.
- Server errors.

Avoid duplicate or excessively noisy announcements.

Use native HTML elements wherever possible.

Do not use placeholders as replacements for labels.

Do not communicate errors through colour alone.

Ensure sufficient colour contrast.

Apply equivalent accessibility principles to the minimal
login form.

==================================================
8. FORM STATE AND HTTP BEHAVIOUR
==================================================

Implement and handle these states:

A. Initial

- Empty form.
- No premature validation errors.

B. Invalid

- Display correct validation messages.
- Focus first invalid field.
- No POST request.

C. Valid

- Send exactly author and text.
- Send trimmed values.
- Use the existing Quotes API service.

D. Submitting

- Display progress feedback.
- Prevent duplicate HTTP requests.
- Ensure the submitted values and displayed draft remain
  consistent.

E. Success

- Handle the real 201 response.
- Announce successful creation.
- Reset appropriate form state.
- Refresh the existing quote list using its existing
  loading and filtering behaviour.
- Avoid duplicate list entries.
- Handle a list refresh failure separately from creation
  success.

F. Backend validation failure

- Map 400 validation errors to their respective fields.
- Preserve entered values.
- Focus the first affected field.
- Clear outdated server errors appropriately when edited.

G. Authentication failure

- Handle 401 and 403 separately.
- Preserve the entered quote.

H. Server or network failure

- Provide a useful accessible error message.
- Preserve the entered values.
- Allow an intentional resubmission.
- Do not automatically retry POST requests.
- Avoid exposing internal backend exception details.

Handle unexpected response bodies safely.

==================================================
9. AUTOMATED TESTS
==================================================

Add meaningful tests using the existing test framework.

Include tests for:

Validation:

- Initial empty state.
- Empty submission.
- Null handling where applicable.
- Whitespace-only author.
- Whitespace-only text.
- Author length 1.
- Author length 200.
- Author length 201.
- Text length 1.
- Text length 1000.
- Text length 1001.
- Valid padded boundary values.
- Leading and trailing whitespace.
- Relevant Unicode and UTF-16 boundaries.

HTTP:

- Correct POST endpoint.
- Exact request body fields.
- Trimmed payload.
- No request when invalid.
- Duplicate submission prevention.
- Successful 201 response.
- 400 field errors.
- 401 handling.
- 403 handling.
- 500 handling.
- 503 handling.
- Network failure.
- Preservation of entered values.
- Intentional resubmission.
- No automatic POST retry.
- Quote list refresh after successful creation.

Accessibility:

- Associated labels.
- Accessible input names.
- Correct aria-invalid transitions.
- Correct aria-describedby relationships.
- No dangling ARIA references.
- First invalid field focus.
- First server-invalid field focus.
- Status and error announcement markup.
- Keyboard interaction where the test environment supports it.

Authentication:

- Correct login request.
- Appropriate bearer attachment.
- No credential leakage to unrelated URLs.
- Sign-out behaviour.
- Expired authentication behaviour.
- Anonymous existing GET functionality remains available.

Regression:

- Existing Day 13 functionality.
- Existing tests.
- Existing quote search and detail behaviour.

Use HTTP mocks where appropriate and label them accurately.

Do not treat mocked tests as proof of a real backend request.

Do not delete existing tests or weaken their assertions
to make the suite pass.

==================================================
10. PRESERVE ORIGINAL AGENT OUTPUT
==================================================

This assessment specifically requires the original
agent-generated form component and template.

After completing your first coherent implementation,
preserve an exact snapshot of the generated implementation
before a separate review or correction phase.

Store snapshots under:

Day14/piece1/evidence/original-output/

Include the relevant:

- Component TypeScript.
- Component HTML.
- Component CSS.
- Validator implementation.
- Request model.
- Relevant HTTP service changes.

Use snapshot extensions or another suitable mechanism
so they are not compiled as duplicate application code.

Create:

Day14/piece1/AGENT-OUTPUT.md

Include:

- Description of the generated implementation.
- Exact source paths.
- Links to original snapshots.
- Original generated component and template, or direct
  links to their complete immutable snapshots.
- Design decisions.
- Dependencies introduced.
- Initial test and build results.
- Any known limitations.

Keep the original snapshots unchanged during later
corrections.

Do not manufacture a defect.
Do not deliberately leave broken code.
Do not invent reviewer findings.

A separate independent review will be performed after
this implementation phase.

==================================================
11. BUILD AND INITIAL VERIFICATION
==================================================

Run:

- The complete Angular unit test suite.
- The production Angular build.
- Relevant TypeScript checks.
- Initial axe accessibility checks where supported.
- git diff --check.
- git status.
- git diff --stat.

If there are untracked files, report them separately
because git diff --stat does not include them.

Report the actual results.

Distinguish:

- Unit tests.
- Mocked HTTP tests.
- Browser tests.
- axe results.
- Real backend tests.
- Manual checks still required.

Do not claim manual keyboard verification from unit tests.

Do not claim screen-reader verification from axe.

Do not claim zero accessibility issues unless the
specified scan actually found zero violations, and
state the scope of that scan.

Do not include passwords, JWTs, authorization headers
or secret values in evidence.

==================================================
12. FINAL REPORT FOR THIS PHASE
==================================================

Return:

1. Current branch and repository root.
2. Complete list of files created and modified.
3. Dependencies installed and their versions.
4. Implementation architecture.
5. Actual POST contract used.
6. Validation implementation explanation.
7. Authentication implementation explanation.
8. Accessibility implementation explanation.
9. Complete original form component TypeScript.
10. Complete original form template HTML.
11. Relevant validator and API service implementation.
12. Automated test results with exact counts.
13. Production build results and budget warnings.
14. Initial axe results and limitations.
15. Original output snapshot paths.
16. Outstanding manual verification requirements.
17. Known limitations and unresolved blockers.
18. Git status and diff summary.

Stop after this phase.

Do not perform a separate independent PR review yet.
Do not generate fictional review findings.
Do not write the final mentor submission.
Do not commit, push, create a PR or merge.

I will independently review the generated implementation
before requesting corrections.
