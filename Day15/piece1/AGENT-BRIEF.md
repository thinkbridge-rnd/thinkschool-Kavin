# Agent brief (original instructions, preserved)

Act as a senior Angular 21 engineer, ASP.NET Core 10
developer and technical mentor.

We are starting my Thinkbridge Thinkschool assessment.

DAY 15 — PIECE 1
HttpClient + Functional Interceptors

WORKSPACE

C:\Users\Kavin\thinkschool-Kavin-day15

BRANCH

day15-piece1-httpclient-interceptors

BASE COMMIT

c545a84

ASSESSMENT FOLDER

Day15/piece1/

The separate Git worktree, branch and assessment folder
have already been created.

Verify the current workspace, branch and Git status
before starting.

Read CLAUDE.md, applicable repository instructions,
existing assessment documentation and coding conventions.

Work exclusively within this worktree.

Do not create another branch or worktree.

==================================================
ORIGINAL ASSESSMENT REQUIREMENTS
==================================================

First, write a characterization test that pins the
real Week 1 API contract.

Use a real endpoint such as:

GET /api/quotes?page=N&size=N

Verify its actual JSON response structure and a real
4xx returning ProblemDetails or ValidationProblemDetails.

The characterization test must be GREEN BEFORE any
production Angular or UI changes.

After that, the assessment requires:

- Angular HttpClient integration
- Functional interceptors
- Authentication header
- Retry idempotent GET requests with backoff
- Typed ProblemDetails error mapping
- Friendly 4xx error messages
- Loading, error and empty states
- Independent verification
- Identification and correction of a genuine agent mistake
- Explanation of what breaks if the API contract changes

For this session complete ONLY Phase 1 and Phase 2.

==================================================
PHASE 1 — EXISTING PROJECT ANALYSIS
==================================================

Inspect the existing backend and frontend.

BACKEND

Identify:

- Actual ASP.NET Core API project.
- Program.cs and endpoint registrations.
- GET /api/quotes implementation.
- GET /api/quotes/{id} implementation.
- POST /api/quotes implementation.
- Pagination parameters and validation limits.
- Actual DTOs and JSON serialization.
- Authentication and authorization configuration.
- JWT token acquisition mechanism.
- ProblemDetails and ValidationProblemDetails.
- Existing database configuration.
- Database migrations and development seed data.
- Existing integration tests.
- Required startup commands.

FRONTEND

Inspect the existing Angular application expected under:

Day13/piece1/quotes-ui/

Identify:

- Angular version.
- Standalone application configuration.
- Existing HttpClient configuration.
- Existing HTTP services.
- Existing authentication and token handling.
- Existing functional interceptors, if any.
- TypeScript interfaces and DTOs.
- Development proxy configuration.
- Loading, error and empty states.
- Day 13 list and detail functionality.
- Day 14 Reactive Forms.
- Day 14 Signal Forms.
- Existing test framework.
- Existing CI configuration.

Reuse the existing architecture and conventions.

Do not create a new Angular application.

==================================================
PHASE 2 — REAL API CHARACTERIZATION TEST
==================================================

Start the actual existing Week 1 Quotes API using
a safe local development configuration.

Use an isolated development database where practical.

Do not modify existing backend behaviour.

Exercise the actual endpoint:

GET /api/quotes?page=1&size=20

Capture and verify:

- HTTP status code.
- Response Content-Type.
- JSON root structure.
- Actual quote property names.
- Actual property data types.
- Pagination metadata, if present.
- Pagination behaviour.

Do not guess the response structure.

Find a genuine, reproducible invalid request that
returns a real 4xx ProblemDetails or
ValidationProblemDetails response.

Investigate invalid pagination first.

Capture:

- Actual request URL.
- Actual HTTP status.
- Actual Content-Type.
- Actual JSON error structure.
- Validation error dictionary, if present.

Write an executable automated characterization test
against the real backend.

Use existing repository tooling where appropriate.

The tests must verify:

1. Successful GET request.
2. Actual response structure.
3. Required quote fields and types.
4. Non-empty data for field assertions.
5. Actual pagination behaviour.
6. Genuine 4xx response.
7. Actual ProblemDetails structure.
8. Correct response media types.

Avoid brittle assertions against dynamic IDs,
timestamps, trace IDs or changing record counts.

Do not use mocked responses as the only evidence
of the real API contract.

Do not change the backend to satisfy the test.

Run the test and make it GREEN before making any
production frontend changes.

Capture the actual execution output.

==================================================
ASSESSMENT DOCUMENTATION
==================================================

Organise the assessment evidence under:

Day15/piece1/
    AGENT-BRIEF.md
    CONTRACT.md
    tests/
    evidence/
        contract/

Follow existing repository conventions where applicable.

AGENT-BRIEF.md:
Preserve my original instructions accurately.

CONTRACT.md:
Document the actual endpoint, response structure,
field types, pagination and error contract.

Evidence:
Save sanitised real responses, reproducible commands
and characterization test execution results.

Do not expose passwords, tokens, connection string
secrets or Azure credentials.

Create a separate local commit containing only the
characterization tests, brief and relevant evidence
after the tests pass.

Suggested commit message:

test(day15): characterize real Quotes API contract before HttpClient changes

Verify the staged diff before committing.

==================================================
STRICT RESTRICTIONS
==================================================

- Do not implement interceptors yet.
- Do not modify production Angular code.
- Do not modify existing UI.
- Do not change backend behaviour.
- Do not modify previous assessment evidence.
- Do not change existing business rules.
- Do not weaken existing tests.
- Do not introduce unnecessary dependencies.
- Do not redesign the application.
- Do not fabricate screenshots or evidence.
- Do not manufacture an intentional bug.
- Do not modify unrelated files.
- Do not modify CLAUDE.md.
- Do not push to GitHub.
- Do not create a PR.
- Do not merge anything.

==================================================
FINAL REPORT — STOP AFTER PHASE 2
==================================================

Return:

1. Workspace and branch verification.
2. Existing frontend and backend architecture.
3. Actual API startup commands.
4. Actual successful endpoint and JSON response.
5. Actual 4xx endpoint and JSON response.
6. Characterization test implementation.
7. Actual test execution results.
8. Files created or modified.
9. Git diff summary.
10. Characterization test commit SHA.
11. Proposed functional interceptor architecture.
12. Potential risks and incorrect assumptions.
13. Confirmation that production frontend code
    remains unchanged.

Keep the response concise and explain technical
decisions in simple English.

If any requirement cannot be verified, report the
actual blocker instead of assuming success.

STOP AFTER PHASE 2 AND WAIT FOR MY REVIEW.
