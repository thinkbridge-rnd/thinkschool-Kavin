Day 13 — Piece 2: A real component from a spec

Act as a senior Angular engineer implementing a small,
maintainable feature for my Thinkschool assessment.

WORKSPACE

Repository: thinkbridge-rnd/thinkschool-Kavin

Expected workspace:
C:\Users\Kavin\thinkschool-Kavin-day13

Expected branch:
day13-piece2-quotes-list-detail

Verify the working directory, branch, git status,
latest origin/main and existing application before editing.

Do not commit, push, merge or create a PR.

OBJECTIVE

Build a strongly typed Angular 21 Quotes List and Detail
feature against my real Week-1 ASP.NET Core Quotes API.

Reuse the existing Angular application at:

Day13/piece1/quotes-ui/

Store new assessment documentation and evidence under:

Day13/piece2/

Preserve Piece 1's original documentation, agent snapshots
and historical evidence.

Do not scaffold a duplicate Angular application.

PHASE 1 — Inspect the real API contract

Inspect the existing QuotesApi endpoint mappings, DTOs,
response models, authentication and integration tests.

Expected endpoints:

GET /api/quotes?page=1&size=20
GET /api/quotes/{id}

Known list fields:

id: number
author: string
text: string

Verify the actual detail route and response fields from
source code and live HTTP responses.

Do not assume list and detail responses are identical.

Verify:
- Successful list response.
- Successful detail response.
- Nonexistent quote response.
- Empty list behavior.
- Authentication requirements.
- Pagination behavior.
- Soft-deleted quote behavior where supported.

Do not invent fields such as createdAt, category, owner,
likes or tags unless returned by the actual endpoint.

Use the existing real development backend.

The previous isolated populated backend may still be
available at localhost:5181 with 12 quotes.

Inspect it before using it.

If unavailable, use the existing reproducible isolated
development seed setup from Day 13 Piece 1.

Do not modify existing user data or production records.
Do not weaken authentication or backend behavior.

PHASE 2 — Strongly typed Angular implementation

Continue using Angular 21, strict TypeScript, standalone
components and zoneless change detection.

Create or extend:

- Typed Quote model.
- Typed detail model if the contract differs.
- QuotesService.
- Quotes list component.
- Quote detail component where appropriate.

Use inject(HttpClient) in the service.
Use inject(QuotesService) in components.

No constructor dependency injection.
No application NgModules.
No explicit or implicit any.
Avoid unsafe type assertions.
Use unknown and appropriate narrowing for unknown errors.

The service must expose typed methods equivalent to:

getQuotes(page: number, size: number)
getQuoteById(id: number)

Use the actual verified API contract and keep URLs
centralized and compatible with the existing proxy.

Do not introduce unnecessary abstractions, repositories,
state libraries or additional frameworks.

PHASE 3 — Signal-based state management

Use Angular signals for:

- List data.
- List loading status.
- List error.
- Selected quote ID.
- Detail data.
- Detail loading status.
- Detail error.

A typed discriminated state signal is acceptable if it
simplifies the implementation.

Preserve the existing searchTerm and filteredQuotes
computed behavior.

Use computed() for derived values where appropriate.
Use effect() only for genuine side effects.

Maintain independent list and detail states.

Requirements:

- Loading list must show a skeleton.
- Successful list must render real quote cards.
- Empty response must show the empty state.
- List failure must show an appropriate error and retry.
- Clicking a quote must make a real GET request by ID.
- Do not populate the detail panel solely by copying
  the existing list object.
- Detail loading must have its own indicator.
- Detail failure must not hide the successful quote list.
- A missing quote must show an appropriate 404 message.
- Retry must request the correct selected quote.
- Closing the panel must clear selection and detail state.
- A failed request must not permanently terminate the
  stream or prevent later selections.

PHASE 4 — Stale-response race handling

Implement proper request cancellation using switchMap
or an equivalent maintainable latest-request-wins solution.

Handle these scenarios:

1. Select quote A and immediately select quote B.
2. Quote A responds after quote B.
3. Close the detail panel during a pending request.
4. Retry after a failed detail request.
5. A cancelled request must not clear the current
   request's loading state.
6. An old error must not replace a newer successful state.
7. Component destruction cleans up outstanding subscriptions.
8. Overlapping list refreshes do not overwrite newer data.
9. Define behavior when list refresh or filtering affects
   the currently selected quote.

Do not use arbitrary setTimeout delays in production code.

Do not silently swallow errors.

Use takeUntilDestroyed or equivalent lifecycle-safe cleanup.

Use modern Angular control flow:

@if
@for with track quote.id
@switch

PHASE 5 — Premium UI/UX

Preserve the existing premium visual identity:

Primary emerald: #006B50
Deep emerald: #003D30
White: #FFFFFF
Soft white: #FAFAF8
Tangerine: #FF8533
Light mint: #E8F5EF

Maintain the existing Apple-inspired minimalist design,
typography, spacing and responsive layout.

Extend the existing interface with:

- Clickable quote cards.
- Subtle hover and selection indicators.
- Smooth detail panel sliding from the right.
- Frosted or soft backdrop where appropriate.
- Elegant full quote presentation.
- Author name.
- Actual quote ID.
- Accessible close button.
- Loading skeleton.
- Friendly error messages.
- Retry action.
- Responsive mobile detail presentation.

Support keyboard selection, Escape to close, appropriate
focus management and focus restoration.

If using a modal drawer, handle focus trapping correctly.

Respect prefers-reduced-motion.

Ensure users can change selection quickly for race testing,
even if the chosen detail layout uses an overlay.

Use CSS transitions and animations without heavy libraries.

Do not add fake buttons, fake data, unnecessary navigation
or unrelated features.

Do not redesign the existing application from scratch.

PHASE 6 — Automated testing

Preserve all existing Piece 1 tests.

Add focused service and component tests covering:

LIST

1. Correct list endpoint and query parameters.
2. Initial loading state.
3. Successful list response.
4. Empty list response.
5. List HTTP failure.
6. List retry and recovery.
7. Existing search functionality remains working.

DETAIL

8. Correct detail endpoint using selected ID.
9. Detail loading before HTTP completion.
10. Successful detail response.
11. Correct author and text rendering.
12. Missing quote 404.
13. Server failure 500.
14. Network failure where practical.
15. Retry after failure.
16. Close clears detail state.
17. Selecting a different quote after failure works.
18. Detail failure preserves list data.

RACE CONDITIONS

19. Rapidly select quote A followed by quote B.
20. Verify previous request cancellation.
21. Verify the latest selected quote remains correct.
22. Close during a pending request.
23. Prevent stale errors from replacing current state.
24. Preserve current loading state after cancellation.
25. Component destruction cleanup.

ACCESSIBILITY AND CONTRACT

26. Keyboard activation.
27. Escape closes the detail panel.
28. Focus restoration.
29. Correct handling of long quotes.
30. Appropriate response contract checks.

Use Angular testing utilities and HttpTestingController
or equivalent deterministic test techniques.

For cancellation tests, assert cancellation directly.
Do not attempt to flush an already cancelled HTTP request.

Where needed, use controlled observables to demonstrate
out-of-order responses and verify latest-selection behavior.

Avoid tests that pass without exercising actual component
behavior.

Do not force manual change detection in a way that hides
zoneless rendering bugs.

Run all existing and new tests in non-watch mode.
Run the production build.
Report actual pass, fail and skip counts.

PHASE 7 — Real integration verification

Exercise the actual list and detail endpoints.

Capture sanitized evidence for:

- HTTP 200 list.
- HTTP 200 detail using a real ID.
- HTTP 404 for a verified nonexistent ID.
- Empty list where available.
- Actual response fields.
- Correct mapping between list and detail records.

If browser tools are available, verify the application
visually at desktop and mobile widths.

Keep automated tests, real integration verification and
personal manual verification clearly separated.

Do not fabricate screenshots, manual observations,
test results or API responses.

PHASE 8 — Preserve agent output

Create:

Day13/piece2/
  README.md
  AGENT-BRIEF.md
  AGENT-OUTPUT.md
  evidence/
    initial/

AGENT-BRIEF.md:
Preserve this exact original instruction verbatim.

AGENT-OUTPUT.md:
Preserve the first completed generated implementation
verbatim before my independent review corrections.

Include the component TypeScript, template, typed models,
service and relevant configuration.

Preserve original generated output after this phase so
that later review corrections can be compared.

Capture genuine initial build output, test output and
sanitized API evidence.

Do not invent a bug or intentionally introduce defects
to satisfy my assessment.

Do not write personal verification claims on my behalf.

I will independently review the implementation before
asking for corrections.

PHASE 9 — Git and CI checks

Confirm the existing Angular GitHub Actions workflow
covers the modified Angular source paths.

Do not change workflows unless a genuine requirement is
identified and reported first.

Do not modify:
- Previous assessment evidence.
- Existing backend behavior.
- Existing CI quality gates.
- Other Git worktrees.
- Unrelated files.

Exclude node_modules, dist, databases, secrets, credentials
and temporary files.

FINAL RESPONSE

Provide a concise report containing:

1. Actual list and detail endpoint contracts.
2. Real response fields and HTTP statuses.
3. Files created and modified.
4. Signal state design.
5. How stale-response protection works.
6. List and detail error handling.
7. Build and automated test results.
8. Existing Piece 1 regression test results.
9. Actual integration verification.
10. Exact PowerShell commands to run the application.
11. Assumptions and unverified behavior.
12. Files and code areas I should independently review.
13. Git diff and status summary.

Execute the implementation now.

Do not commit, push, create a PR or merge.

Stop after implementation so I can independently
review the generated feature.

Keep token usage low and avoid repeated explanations.
