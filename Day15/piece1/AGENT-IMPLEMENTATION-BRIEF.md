# Agent implementation brief (Phase 3, original instructions, preserved)

Proceed with Phase 3 of Day 15 Piece 1.

I have reviewed your Phase 1 and Phase 2 report.

The characterization test reportedly passed 13/13
against the real Week 1 Quotes API.

The characterization test commit is:

45fb132

Continue in the existing worktree:

C:\Users\Kavin\thinkschool-Kavin-day15

Branch:

day15-piece1-httpclient-interceptors

Verify the workspace, branch, current HEAD and Git
status before implementing anything.

Preserve the characterization-test-first Git history.

==================================================
MY CODE REVIEW FINDING — IMPORTANT
==================================================

I identified an incorrect assumption in your proposed
interceptor registration order.

You proposed:

withInterceptors([
  authInterceptor,
  retryInterceptor,
  errorInterceptor
])

You stated that error mapping would happen only after
retries were exhausted.

However, Angular processes responses in reverse
interceptor registration order.

With your proposed order, the error interceptor receives
the HTTP failure before the retry interceptor.

If it converts HttpErrorResponse into a typed ApiError,
the retry interceptor may lose access to the original
HttpErrorResponse and fail to retry correctly.

Investigate and verify this independently.

The expected registration order is:

withInterceptors([
  authInterceptor,
  errorInterceptor,
  retryInterceptor
])

The retry interceptor must receive the original HTTP
error before final error mapping.

Write a focused automated regression test that exercises
the complete interceptor chain.

Where practical, run the test with the originally
proposed order and capture the actual failure.

Then correct the registration order and capture the
passing result.

Demonstrate:

- A transient 503 triggers the expected retries.
- An eventual successful response reaches the consumer.
- Exhausted retries produce one final typed error.
- Error mapping does not occur on intermediate failures.
- A 400 validation error is mapped immediately
  without retrying.

Do not weaken the test to make either ordering pass.

Do not manufacture a failure or misrepresent a design
review finding as a reproduced production bug.

Preserve accurate before-and-after evidence.

==================================================
VERIFIED BACKEND CONTRACT
==================================================

Use the real contract established in CONTRACT.md and
the existing characterization test.

GET /api/quotes?page=1&size=20

Returns:

200 OK
application/json

Bare array of:

{
  id: number,
  author: string,
  text: string
}

There is no pagination wrapper or total count.

Invalid numeric pagination returns:

400 application/problem+json

With errors.pagination containing validation messages.

Non-numeric pagination can return a shorter
ProblemDetails without an errors dictionary.

401 and 404 may return empty response bodies.

GET requests are anonymous.

POST /api/quotes requires bearer authentication.

Do not change the backend contract.

==================================================
TASK 1 — HTTPCLIENT INTEGRATION
==================================================

Reuse the existing Angular 21 standalone, zoneless,
signals-first application under:

Day13/piece1/quotes-ui/

Inspect existing services before modifying them.

Reuse existing HttpClient configuration and DTOs.

Use functional interceptors with HttpInterceptorFn.

Use provideHttpClient and withInterceptors.

Use inject() where dependencies are required.

Maintain existing Observable and signal conventions.

Do not create another Angular application.

Do not introduce unnecessary third-party dependencies.

==================================================
TASK 2 — AUTHENTICATION INTERCEPTOR
==================================================

Review and reuse the existing authInterceptor.

Verify that:

- Eligible protected API requests receive the
  Authorization: Bearer header.
- Anonymous GET requests continue working.
- Missing tokens do not generate Bearer null or
  Bearer undefined.
- Existing explicit Authorization headers are preserved.
- Tokens are never attached to unrelated external URLs.
- URL matching checks the intended API origin and path.
- Login and other token acquisition endpoints do not
  receive inappropriate bearer headers.
- Request immutability is preserved using clone().
- Tokens are never printed or saved in evidence.

Preserve the existing token management approach.

Do not introduce token storage changes, refresh token
rotation or a new authentication flow.

Add focused automated tests for the actual behaviour.

==================================================
TASK 3 — RETRY INTERCEPTOR
==================================================

Implement a functional retry interceptor using RxJS.

Assessment scope:

Retry eligible GET requests only.

Do not automatically retry:

- POST
- PUT
- PATCH
- DELETE
- Any 4xx response

Retry only appropriate transient HTTP failures:

- Status 0 for eligible network failures
- 502 Bad Gateway
- 503 Service Unavailable
- 504 Gateway Timeout

Use bounded exponential backoff.

Suggested configuration:

Maximum retries: 3
Initial delay: 500 ms
Second delay: 1000 ms
Third delay: 2000 ms

Maximum total attempts: 4 including the original.

Keep the solution simple, readable and testable.

If using jitter or Retry-After, justify the additional
complexity, bound the delays, and ensure deterministic
automated tests.

Use RxJS retry and timer or an equivalent suitable
approach.

Respect request cancellation and unsubscription.

Do not retry requests that have been cancelled.

Ensure Day 13 switchMap cancellation and stale-response
protection remain intact.

Avoid nested subscriptions, manual recursive retries,
unbounded retries and unnecessary abstractions.

==================================================
TASK 4 — TYPED ERROR MAPPING
==================================================

Review the existing quote-api-errors.ts implementation
and Day 14 form error handling.

Reuse or extend the existing architecture where suitable.

Implement a predictable strongly typed application
error model.

Support appropriate error categories such as:

- validation
- bad-request
- unauthorized
- forbidden
- not-found
- network
- server
- unknown

Preserve useful information including:

- HTTP status
- Friendly user-facing message
- Validation errors where present
- Relevant ProblemDetails properties where appropriate

Handle safely:

1. ValidationProblemDetails with errors.pagination.
2. ProblemDetails without an errors dictionary.
3. Empty 401 response.
4. Empty 404 response.
5. Empty or null response bodies.
6. Malformed problem response shapes.
7. Network failure.
8. Server failure.
9. Unexpected response formats.

Use safe runtime type guards.

Do not rely on unchecked TypeScript type assertions
for untrusted response bodies.

Do not expose raw backend exceptions, stack traces,
HTML error pages or sensitive information to users.

Do not discard the existing Day 14 field-level
validation behaviour.

Avoid mapping the same error twice.

==================================================
TASK 5 — UI INTEGRATION
==================================================

Integrate the typed error handling into the existing
Quotes Explorer.

Preserve:

- Angular signals
- Standalone components
- Zoneless behaviour
- Existing quote list
- Existing detail panel
- Existing filtering
- Existing pagination behaviour
- Reactive Forms
- Signal Forms
- Accessibility features
- Existing responsive design
- Existing emerald, white and tangerine theme

Ensure these states work correctly:

1. Loading
2. Successful response
3. Empty response
4. Network failure
5. Friendly validation error
6. Missing quote
7. Retry exhaustion
8. Successful recovery

Avoid showing intermediate error messages during
automatic retries.

Provide a deterministic way to exercise a genuine
backend 400 through the Angular HTTP pipeline during
manual verification.

Prefer a test-only or development-only mechanism if
the existing UI prevents invalid pagination.

Do not weaken production validation or introduce
permanent debug controls solely for screenshots.

Preserve accessible error announcements and existing
keyboard navigation.

==================================================
TASK 6 — AUTOMATED TESTING
==================================================

Use the existing Angular Vitest and HTTP testing
infrastructure.

Include tests for:

AUTHENTICATION

- Protected request with valid token.
- Missing token.
- Anonymous GET.
- Existing Authorization header.
- External URL.
- Authentication endpoint exclusions.

RETRY

- Successful GET without retry.
- GET 503 followed by 200.
- GET 502 followed by 200.
- GET 504 followed by 200.
- Eligible network failure followed by success.
- Retry exhaustion.
- Exact request attempt count.
- Exponential delays using fake time.
- 400 does not retry.
- 401 does not retry.
- 403 does not retry.
- 404 does not retry.
- POST does not retry.
- PUT, PATCH and DELETE do not retry.
- Cancellation during backoff.
- No stale requests after cancellation.

ERROR MAPPING

- Real pagination ValidationProblemDetails shape.
- ProblemDetails without errors.
- Empty 401 and 404 responses.
- Empty and malformed error bodies.
- Network errors.
- Server errors.
- Safe fallback messages.

INTERCEPTOR CHAIN

- Actual production registration order.
- Retry before final error mapping.
- Eventual success after transient failure.
- Single final error after retry exhaustion.
- Immediate mapping of non-retryable failures.

UI

- Loading.
- Success.
- Empty.
- Friendly error display.
- Retry and recovery.
- Existing form validation.
- Existing detail request cancellation.

Use Angular HttpTestingController where appropriate.

Use deterministic fake timers.

Avoid real waiting in unit tests.

Do not replace the existing real backend
characterization tests with mocked tests.

==================================================
TASK 7 — REGRESSION VERIFICATION
==================================================

Run:

1. Existing Angular tests before changes, if practical.
2. New focused interceptor tests.
3. Complete Angular test suite.
4. Angular production build.
5. Existing lint or type checking where configured.
6. Original real API characterization test again
   against an isolated backend instance.
7. git diff --check.
8. Review all changed files.

Use the existing repository commands and package manager.

Report exact passing and failing counts.

Clearly distinguish any pre-existing warnings or
failures from new regressions.

Do not modify build budgets or weaken existing tests
to obtain a passing result.

==================================================
TASK 8 — EVIDENCE
==================================================

Store relevant evidence under:

Day15/piece1/evidence/automated/
Day15/piece1/evidence/review/

Save:

- Focused interceptor test results.
- Full Angular test results.
- Production build output.
- Real API characterization rerun results.
- Interceptor ordering investigation.
- Actual before-and-after regression evidence.
- Reproducible commands.

Create:

Day15/piece1/AGENT-IMPLEMENTATION-BRIEF.md

Preserve this implementation brief accurately.

Create:

Day15/piece1/REVIEW.md

Include:

- Your original interceptor ordering proposal.
- My review finding.
- Why response ordering matters.
- The actual investigation.
- What failed, if reproduced.
- The correction.
- Regression test proving the final behaviour.

Clearly separate my review finding from any additional
issues discovered by you.

Do not overwrite the original characterization evidence.

Do not fabricate manual verification.

I will perform manual browser verification and capture
screenshots myself after reviewing your implementation.

==================================================
STRICT RESTRICTIONS
==================================================

- Do not modify backend behaviour.
- Do not modify previous assessment evidence.
- Do not modify CLAUDE.md.
- Do not redesign the frontend.
- Do not introduce unrelated features.
- Do not add unnecessary dependencies.
- Do not implement JSON Patch endpoints unless an
  existing assessment requirement explicitly needs them.
- Do not modify CI unless separately requested.
- Do not remove existing business rules.
- Do not expose credentials.
- Do not change Git branches.
- Do not amend the characterization commit.
- Do not commit the implementation yet.
- Do not push.
- Do not create a PR.
- Do not merge.
- Do not claim manual verification is complete.

==================================================
FINAL REPORT
==================================================

After implementation, stop and report:

1. Current branch and HEAD.
2. Files created and modified.
3. Interceptor registration order.
4. Complete source of each interceptor.
5. Typed error mapping implementation.
6. How existing authentication was reused.
7. Retry conditions and timing.
8. Interceptor ordering regression findings.
9. Before-and-after test results.
10. Complete Angular test results.
11. Production build results.
12. Real backend characterization rerun results.
13. Existing functionality preserved.
14. Remaining risks or limitations.
15. Git diff summary.
16. Exact backend and frontend startup commands
    for my manual verification.
17. Recommended manual verification scenarios
    and expected results.

Explain the implementation in simple English.

STOP AFTER IMPLEMENTATION AND AUTOMATED TESTING.

Wait for my independent review before committing
or proceeding to GitHub.
