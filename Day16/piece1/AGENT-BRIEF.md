# Agent brief: Day 16 Piece 1

The original implementation brief, saved verbatim as given before any work started
(Phase 1 requirement). It is the contract this piece was built and checked against.

---

Act as a senior Angular 21 engineer and technical mentor.

Implement Day 16 Piece 1 — Routing, Lazy Loading, Guards
and View Transitions in my existing Thinkschool project.

Repository: thinkbridge-rnd/thinkschool-Kavin
Branch: day16-piece1-routing-guards
Frontend: Day13/piece1/quotes-ui
Assessment documentation: Day16/piece1/

First read repository instructions, inspect the existing
Angular application, Day15 interceptors, authentication,
quote services, detail component and Week-1 backend.

REAL API CONTRACT

GET /api/quotes?page=1&size=20
Returns a JSON array containing id, author and text.

GET /api/quotes/{id}
Returns an individual quote.
Missing quote returns 404.

Use the actual numeric id field as the Angular route
parameter :id. Verify the contract against backend source
and running API before implementation.

PHASE 1 — INSPECTION

- Verify branch, working directory and git status.
- Identify existing frontend and backend startup commands.
- Inspect authentication and token handling.
- Identify existing tests, routing and component structure.
- Run relevant baseline tests.
- Save my original implementation brief in
  Day16/piece1/AGENT-BRIEF.md.
- Report any contract mismatch before proceeding.

PHASE 2 — IMPLEMENTATION

1. Configure Angular standalone routing using provideRouter.

2. Implement routes:
   / -> redirect to /quotes
   /quotes -> public lazy-loaded quotes list
   /quotes/:id -> protected lazy-loaded quote detail
   /login -> existing login flow or adapted login page
   ** -> friendly not-found page

3. Use loadComponent with dynamic imports.
   Ensure detail code is not eagerly imported or preloaded.

4. Implement functional CanActivateFn auth guard.
   Reuse existing authentication state.
   Handle missing and expired credentials.
   Return UrlTree or RedirectCommand when unauthenticated.
   Preserve a safe internal returnUrl after login.
   Do not introduce fake authentication.
   Do not change backend authorization requirements.

5. Read :id reactively using ActivatedRoute.
   Validate against the backend ID type and range.
   Reject malformed, zero, negative and out-of-range IDs
   before making HTTP requests.
   Handle direct navigation, refresh and parameter changes.
   Cancel stale requests using switchMap where appropriate.

6. Fetch detail using the existing API service and
   GET /api/quotes/{id}.
   Handle loading, success, 404, network failure and retry.
   Preserve Day15 interceptors and typed error handling.

7. Implement Angular withViewTransitions().
   Add smooth list-to-detail and back transitions.
   Respect prefers-reduced-motion.
   Provide graceful fallback for unsupported browsers.

8. Preserve existing Angular 21 signals, zoneless setup,
   standalone components, emerald/white/tangerine theme,
   responsive layout, accessibility, search, forms,
   authentication and existing functionality.

9. Use routerLink, router-outlet and meaningful navigation.
   Preserve list state where practical.

PHASE 3 — TESTING

Add meaningful automated tests covering:

- Authenticated guard passes.
- Anonymous guard redirects.
- Expired credentials redirect.
- Valid ID calls the exact detail endpoint.
- Invalid IDs make zero detail HTTP requests.
- Missing quote displays 404 state.
- Route parameter changes update the displayed quote.
- Stale detail responses cannot overwrite current data.
- Login return navigation.
- Unknown route handling.
- Existing functionality remains working.

Run relevant existing tests, new tests and production build.
Inspect generated lazy chunks.

PHASE 4 — REVIEW AND EVIDENCE

Create under Day16/piece1/:

- AGENT-BRIEF.md
- README.md
- ROUTING-EXPLANATION.md
- VERIFICATION.md
- MANUAL-TESTING.md
- evidence/manual/

Include actual file paths, implementation explanations,
test results and API contract evidence.

Keep manual browser verification marked PENDING until
I personally verify it.

Do not invent screenshots, defects, test results,
network observations or mentor evidence.

CONSTRAINTS

- Modify the existing application.
- Do not create a duplicate Angular project.
- Do not modify backend behaviour.
- Avoid unrelated refactoring and dependency upgrades.
- Never expose credentials, signing keys or tokens.
- Do not weaken existing tests, security or CI.
- Do not commit, push, create PR or merge yet.

Finish by providing a concise report:

1. Files changed.
2. Actual route configuration.
3. Actual guard implementation.
4. Actual detail route implementation.
5. Build and test results.
6. Potential defects and assumptions for my review.
7. Exact PowerShell commands to start backend/frontend.
8. How to obtain valid local login credentials safely.
9. Manual browser verification instructions.

Keep output concise. Avoid dumping unrelated source code.
