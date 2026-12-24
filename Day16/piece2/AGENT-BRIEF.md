# Day 16 Piece 2: original agent brief (verbatim)

Saved as required by Phase 1. This is the brief as given, unedited.

---

Act as a senior Angular 21 engineer, technical mentor
and code reviewer.

Implement Day16 Piece2 — State Management, Signals First
in my existing Thinkschool Quotes Explorer application.

Repository: thinkbridge-rnd/thinkschool-Kavin
Branch: day16-piece2-signals-store
Worktree:
C:\Users\Kavin\thinkschool-Kavin-day16-piece2

Frontend: Day13/piece1/quotes-ui
Assessment docs: Day16/piece2/

Read applicable repository instructions first.

Use Angular MCP tools if already available and useful.
Report their availability honestly.

OBJECTIVE

Refactor the existing quotes list feature into a
signal-based state management service while preserving
existing application behaviour.

Do not create another Angular application.
Do not install NgRx or SignalStore.

REAL WEEK-1 API CONTRACT

GET /api/quotes?page=1&size=20

Returns a bare JSON array:

[
  {
    "id": 1,
    "author": "Kavin",
    "text": "Slow progress is better than no progress"
  },
  {
    "id": 2,
    "author": "Kavin",
    "text": "Practice make a man perfect"
  }
]

GET /api/quotes/{id}
Uses numeric id.

POST /api/quotes
Verify actual request, response and authentication
requirements before relying on its behaviour.

Do not assume an items wrapper, totalCount field,
additional identifiers or undocumented API fields.

PHASE 1 — INSPECTION AND BASELINE

Inspect:

- quotes-list-state.ts
- quotes-explorer.ts and its template
- quotes.service.ts
- quote.model.ts
- Existing create-quote forms
- Existing HTTP interceptors
- Day16 Piece1 routes and guards
- Existing tests and browser checks
- Relevant backend endpoints

Verify the real API contract using backend source
and an isolated local API where possible.

Run npm ci and relevant baseline tests.
Record actual baseline results.

Save this original brief in:
Day16/piece2/AGENT-BRIEF.md

Identify existing state ownership and lifecycle issues.

PHASE 2 — SIGNAL-BASED STORE

Refactor the existing QuotesListState into a dedicated
signal-based store service, or replace it cleanly if justified.

Avoid duplicate sources of truth.

Requirements:

1. Use @Injectable and inject().
2. Use private writable signal() state.
3. Expose readonly state to components.
4. Use computed() for derived state.
5. Keep HTTP communication in the existing QuotesService.
6. Keep component-specific UI effects such as document
   title and animation handling in the component.
7. Preserve standalone Angular 21 and zoneless behaviour.
8. Do not introduce unnecessary abstractions.

Model:

- Loaded quotes
- Search term
- Filtered quotes
- Loaded quote count
- Filtered quote count
- Initial loading
- Refreshing
- Success
- Empty API response
- Search with zero matches
- Initial request failure
- Refresh failure
- Friendly error message

Provide clear actions where appropriate:

- load()
- refresh()
- retry()
- setSearchTerm()
- clearSearch()
- Refresh after successful quote creation

Use actual existing application conventions.

Search must remain local and must not generate additional
HTTP requests.

Preserve case-insensitive matching against author and text.

Keep server data authoritative.

Do not invent total quote counts from a paginated response.
Do not assume a newly created quote belongs on page one.

PHASE 3 — RELIABILITY AND CONCURRENCY

Handle:

- Two overlapping refresh requests.
- Slow older response arriving after a newer request.
- Search changes during an HTTP request.
- Failed initial load followed by retry.
- Failed refresh while existing quotes are available.
- Empty response after a previously populated response.
- Navigation to detail and returning to the list.
- Correct handling of page and size changes.
- Successful creation followed by list refresh.
- Store lifetime and subscription cleanup.

Use RxJS switchMap or an equivalent justified approach
for latest-request-wins behaviour.

Ensure cancelled or stale requests cannot incorrectly
change data, loading or error state.

Preserve previous successful data during refresh where
appropriate and display refresh failure clearly.

Avoid duplicate subscriptions, uncontrolled effects,
unnecessary API calls and mutable array updates.

PHASE 4 — TESTING

Write meaningful behaviour-based tests for:

1. Initial state.
2. Loading state.
3. Successful API response.
4. Exact real list endpoint and query parameters.
5. Bare-array API response.
6. Empty array.
7. Error state and friendly message.
8. Retry after failure.
9. Search by author.
10. Search by quote text.
11. Case-insensitive filtering.
12. Clearing search.
13. Search with no matches.
14. Zero additional HTTP requests during filtering.
15. Correct computed counts.
16. Concurrent refresh requests.
17. Stale responses cannot overwrite newer results.
18. Refresh failure with existing data.
19. Successful creation and revalidation.
20. Returning from detail preserves appropriate state.
21. Correct page/size cache behaviour.
22. Components cannot directly write store signals.
23. Existing routing, guards and interceptors still work.

Use Angular HTTP testing tools for controlled failures,
empty responses and deterministic concurrency tests.

Run the complete Angular test suite, production build
and existing routing browser checks.

Verify against a real isolated backend where possible.

Do not modify the existing user's database or running
servers without authorization.

Report baseline and final test counts honestly.
Explain any removed or rewritten tests.

PHASE 5 — ARCHITECTURE DECISION

Draft a short decision explaining:

- Why signal() + computed() + a service is sufficient
  for this feature today.
- When Angular SignalStore would become appropriate.
- When full NgRx Store and Effects would be justified.
- Concrete examples using Quotes Explorer, such as
  shared quote entities, collections, concurrent writes,
  optimistic updates, rollback and cross-feature state.

Avoid arbitrary rules based only on component count.

Keep this as a draft for my independent judgment.

PHASE 6 — DOCUMENTATION

Create:

Day16/piece2/AGENT-BRIEF.md
Day16/piece2/README.md
Day16/piece2/STATE-MANAGEMENT.md
Day16/piece2/VERIFICATION.md
Day16/piece2/MANUAL-TESTING.md
Day16/piece2/evidence/manual/README.md

Include:

- Actual API contract.
- Previous versus new state ownership.
- Actual signal-based store source.
- Component integration.
- Concurrency behaviour.
- Architecture decision draft.
- Automated test results.
- Real API verification.
- Manual browser verification instructions.
- What would break if the API contract changes.

Ensure documentation code samples match actual source.

Keep manual checks marked PENDING until I perform them.

Do not fabricate screenshots, defects, observations,
test results or personal reflections.

CONSTRAINTS

- Preserve Day13, Day14, Day15 and Day16 Piece1 features.
- Preserve existing emerald, white and tangerine UI.
- No unrelated redesign.
- No backend behaviour changes.
- No CI weakening.
- No unnecessary dependencies.
- Do not modify previous assessment documentation.
- Do not expose credentials, tokens or signing keys.
- Do not manufacture a bug for assessment.
- Do not commit, push, create PR or merge.

FINAL OUTPUT

Provide a concise report:

1. Existing architecture and baseline.
2. Real API contract verified.
3. Files changed.
4. Complete final signal-based store source.
5. Relevant component integration.
6. State transition behaviour.
7. Automated tests and production build results.
8. Concurrency test evidence.
9. Potential defects and assumptions for my independent
   PR review, with file paths and line numbers.
10. Draft SignalStore / NgRx adoption rule.
11. Exact PowerShell startup commands.
12. Manual verification checklist.

Keep output focused. Stop after implementation and
verification for my independent review.
