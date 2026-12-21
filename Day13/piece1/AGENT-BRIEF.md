# AGENT-BRIEF.md

## Part 1 — Original implementation brief (verbatim)

Day 13 — Piece 1: Angular 21 Signals + Zoneless + Standalone

Act as a senior Angular engineer. Implement this assessment
in my existing Thinkschool Quotes API repository.

WORKSPACE CHECK

- Expected directory: C:\Users\Kavin\thinkschool-Kavin-day13
- Expected branch: day13-piece1-angular-signals
- Verify current directory, branch, git status and origin/main.
- Do not modify previous assessments or other worktrees.
- Work only under Day13/piece1/.
- Do not commit, push, merge or create a PR yet.

PHASE 1 — Inspect the existing backend

Inspect QuotesApi source code, endpoint mappings, DTOs,
authentication, pagination, database configuration and
launchSettings.json.

Expected Week-1 endpoint:
GET /api/quotes?page=1&size=20

Expected quote fields:
id, author, text

Verify these against the actual implementation and a live
HTTP response. Do not assume the response envelope or fields.

Use the existing Week-1 quotes endpoint, not the Day 12
summaries endpoint.

Start the real backend using its existing configuration.
Do not modify backend behavior or existing database records.
Never expose credentials or tokens.

PHASE 2 — Scaffold Angular 21

Create Day13/piece1/quotes-ui using Angular CLI 21.

Requirements:
- Angular 21 explicitly, not latest major.
- Strict TypeScript.
- Standalone architecture.
- No application NgModules.
- Zoneless change detection.
- No Zone.js dependency or polyfill.
- bootstrapApplication().
- provideHttpClient().
- inject() instead of constructor injection.
- No nested Git repository.
- No unnecessary packages or overengineering.

PHASE 3 — Build Quotes Explorer

Create a typed Quote model matching the real API contract.

Create QuotesService using inject(HttpClient).
Connect to the real API through an Angular development proxy
or appropriate environment configuration.

Create a standalone Quotes Explorer component with:

- quotes = signal<Quote[]>([])
- searchTerm = signal('')
- loading/error state using signals
- filteredQuotes = computed(...) depending on BOTH
  quotes() and searchTerm()

Filtering must:
- Search author and text.
- Be case-insensitive.
- Trim whitespace.
- Update automatically when either signal changes.
- Clearly indicate filtering is for the currently loaded page.
- Avoid additional HTTP requests while typing.

Use effect() for a meaningful side effect such as updating
the browser document title with the filtered quote count.

Do not use effect() to duplicate computed state.
Do not use manual change detection as a workaround.

Use modern Angular control flow:
- @if for conditional messages and result counts.
- @for (quote of filteredQuotes(); track quote.id)
  for rendering quotes.
- @switch for loading, success and error states.

Handle:
- Initial loading
- Successful response
- Empty API response
- No matching search results
- API failure
- Retry
- Refresh
- Subscription cleanup
- Stale responses during refresh

UI REQUIREMENTS

Build a clean, modern, responsive Quotes Explorer dashboard.

- Professional white and subtle blue colour theme.
- Clear heading and typography.
- Search input.
- Quote cards with author and text.
- Result count.
- Refresh button.
- Loading indicator.
- Helpful empty and error states.
- Accessible controls and keyboard navigation.
- Mobile responsive.
- No unnecessary animations or external UI frameworks.

PHASE 4 — Automated tests

Use the Angular 21 testing setup and HttpTestingController
or appropriate Angular testing utilities.

Cover:
1. Correct endpoint and pagination parameters.
2. Successful response.
3. Empty API response.
4. Author filtering.
5. Text filtering.
6. Case-insensitive filtering.
7. Whitespace-only input.
8. No matching results.
9. Computed updates when searchTerm changes independently.
10. Computed updates when quotes changes independently.
11. API error.
12. Retry after failure.
13. Refresh behavior.
14. Rendered quote list.
15. Document title effect.
16. No additional HTTP requests during filtering.

Ensure tests genuinely verify zoneless behavior.
Avoid unnecessary manual detectChanges() calls that could
hide change detection issues.

Mocks are allowed only in automated tests.
The running application must use the actual Quotes API.

PHASE 5 — Build and verification

- Install dependencies.
- Run production build.
- Run all frontend tests in non-watch mode.
- Verify Angular version and zoneless configuration.
- Start frontend and backend where possible.
- Verify actual API integration.
- Check browser console and network if browser tools exist.
- Report real errors, warnings and limitations.
- Fix compilation and test failures.
- Do not fabricate evidence or test results.

PHASE 6 — Preserve assessment evidence

Create:

Day13/piece1/
  quotes-ui/
  AGENT-BRIEF.md
  AGENT-OUTPUT.md
  evidence/

AGENT-BRIEF.md:
Preserve my exact implementation brief verbatim.

AGENT-OUTPUT.md:
Preserve the generated implementation verbatim, including
component, template, service, model, bootstrap and relevant
configuration before my independent review corrections.

Save genuine build output, test output and sanitized API
response evidence under evidence/.

Do not invent a mentor verification log.
Do not invent a bug or intentionally introduce mistakes.
I will independently review your generated implementation
and provide corrections in a separate phase.

FINAL RESPONSE

Return a concise report containing:

1. Actual backend endpoint and JSON contract.
2. Angular, Node and npm versions.
3. Files created.
4. How every assessment requirement is implemented.
5. Build results and actual test counts.
6. Backend and frontend URLs.
7. Exact PowerShell commands to run both applications.
8. Any assumptions or unverified behavior.
9. Git status, including untracked files.
10. Anything that requires my independent review.

Execute the implementation now. Do not stop at planning.

Keep token usage low by avoiding repeated explanations,
unnecessary file dumps and unrelated repository exploration.

Do not commit, push, merge or create a PR.
Stop after implementation and verification.

---

## Part 2 — Additional UI/UX design instruction (verbatim, sent mid-implementation; supersedes the blue/white theme)

ADDITIONAL UI/UX DESIGN REQUIREMENTS — DAY 13 PIECE 1

Update the existing frontend design requirements in my previous
prompt. Replace the previous blue and white theme with the
following premium design direction.

Preserve ALL original assessment requirements, backend integration,
Angular 21 architecture, signals, zoneless behavior, tests and
verification requirements.

DESIGN VISION

Create a premium, minimalist Quotes Explorer application inspired
by Apple's design philosophy, typography, spacing, visual hierarchy
and smooth micro-interactions.

The application should feel elegant, calm, modern and polished.
Avoid generic admin dashboards and excessive visual decoration.

COLOUR SYSTEM — 60/30/10 RULE

60% — Emerald dominant:
Primary emerald: #006B50
Deep emerald: #003D30
Rich emerald: #008060

30% — White:
Soft white: #FAFAF8
Pure white: #FFFFFF

10% — Tangerine accent:
Tangerine: #FF8533
Soft tangerine: #FFF0E5

Supporting:
Light mint: #E8F5EF
Primary text: #102D25
Secondary text: #52655F

Implement reusable CSS custom properties for colours,
spacing, shadows, border radius and animations.

Use tangerine sparingly for visual highlights.
Maintain WCAG AA contrast for readable text and controls.

LAYOUT

1. Navigation
- Minimal and elegant.
- Custom original quotation-mark logo.
- Brand name: Quotes.
- Subtle frosted-glass appearance where appropriate.
- Functional refresh button with a clean SVG icon.
- No unnecessary navigation links or fake controls.

2. Hero section
- Rich emerald background with a subtle tonal gradient.
- Large premium typography.
- Heading: "Words worth keeping."
- Short meaningful supporting text.
- Subtle oversized decorative quotation marks.
- Generous spacing and strong visual hierarchy.
- Avoid excessive gradients and decorative blobs.

3. Search experience
- Prominent white rounded search field.
- Minimal inline SVG search icon.
- Placeholder: "Search quotes or authors..."
- Clear search button when input contains text.
- Smooth focus transition.
- Dynamic result count.
- Instant filtering using existing computed signals.

4. Quote cards
- Responsive grid.
- Three columns on wide desktop screens.
- Two columns on tablets.
- One column on mobile.
- White surfaces with soft borders and subtle shadows.
- 20–24px corner radius.
- Elegant quotation typography.
- Small tangerine quotation-mark accents.
- Author displayed clearly beneath the quote.
- Comfortable padding and consistent spacing.
- Handle long quotes and author names gracefully.
- Preserve content readability.
- No random stock images or fake avatars.

5. Typography
- Use a premium system font stack:
  -apple-system, BlinkMacSystemFont, "Inter",
  "Segoe UI", sans-serif.
- Use fluid typography with CSS clamp().
- Carefully balance font weights, spacing and line height.

APPLE-INSPIRED MOTION

Implement lightweight CSS-based animations:

- Initial hero entrance: fade + translateY(12px), 450ms.
- Initial card entrance: subtle staggered fade, 350ms.
- Limit stagger delays to avoid slow rendering.
- Card hover: translateY(-4px), 220ms.
- Button press: scale(0.97), 120ms.
- Search focus: subtle emerald ring, 250ms.
- Search result transitions: subtle fade, 200ms.
- Refresh icon: smooth rotation while refreshing.
- Loading state: premium skeleton shimmer.
- Use smooth cubic-bezier easing.
- Respect prefers-reduced-motion.
- Avoid replaying entrance animations on every keystroke.
- Avoid layout shifts and unnecessary movement.
- Prefer transform and opacity animations.

Do not add heavy animation libraries, GSAP, Bootstrap,
Angular Material, Tailwind or unnecessary dependencies.
Use Angular 21 and clean CSS/SCSS.

APPLICATION STATES

Design every state with equal attention:
- Initial loading skeleton.
- Successful quote list.
- Empty database.
- No matching search results.
- Backend unavailable.
- Retry and refresh.
- Long quote content.

ACCESSIBILITY AND PERFORMANCE

- Semantic HTML.
- Keyboard navigation.
- Visible focus indicators.
- Accessible SVG icons and button labels.
- Appropriate screen reader announcements.
- Responsive from 320px to large desktop screens.
- No horizontal overflow.
- No unnecessary API calls during searching.
- No timers used to simulate loading.
- No hardcoded sample quotes in production.
- Keep animations compatible with zoneless Angular.

ENGINEERING REQUIREMENTS

- Preserve standalone components.
- Preserve signal(), computed() and effect().
- Preserve inject().
- Preserve @if, @for with track quote.id and @switch.
- Preserve the real Quotes API integration.
- Keep business logic separate from presentation.
- Avoid overengineering and unnecessary components.
- Make styling reusable for future Angular assessments.

VISUAL VERIFICATION

If browser automation is available, inspect the rendered
application at:

- Desktop: 1440x900
- Tablet: 768x1024
- Mobile: 390x844

Check alignment, spacing, text overflow, card consistency,
animations and colour contrast.

Capture genuine screenshots under Day13/piece1/evidence/
if browser tools are available.

Review the screenshots yourself and correct visible issues.
Do not fabricate screenshots or visual verification results.

Run the production build and all tests after styling.

Update AGENT-BRIEF.md to preserve this additional design
instruction alongside the original prompt.

Preserve the original generated output and clearly identify
the subsequent design revision.

Do not commit, push or merge.

Keep output concise and report the implementation results.
