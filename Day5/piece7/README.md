# Day 5 Piece 7 — Live smoke test and Week 1 reflection (Attempt 2)

Mentor feedback on attempt 1: "repo link is missing". Attempt 1's work was never committed or pushed. This folder is the committed record.

- Repository: https://github.com/thinkbridge-rnd/thinkschool-Kavin
- Branch: `day5-piece7-attempt2`
- Folder: `Day5/piece7`

## Status

| Requirement | Status |
|---|---|
| Smoke test of the deployed API with real results | **PASS for unauthenticated requests: 25/25** (`evidence/01-smoke-results.txt`) |
| Authenticated end-to-end paths on the deployed app | **SKIPPED**: no usable account and no sign-in flow (`evidence/02-authenticated-smoke-results.txt`) |
| Endpoint-by-endpoint table | Done (`evidence/03-endpoint-verification.md`) |
| Application Insights query and results | Saved (`evidence/05-appinsights-query.md`) |
| Week 1 reflection, about 500 words, four questions | **Done: 572 words, 4 of 4 answered** (`reflection.md`, `evidence/04-reflection-requirement-mapping.md`) |
| Reflection emailed to sai@zpqv.com, subject "Kavin V week-1 reflection" | **CONFIRMED by the author (self-reported) for the original reflection only** — see "Email confirmation" below. The revised 572-word version has **not** been emailed. |

## Smoke test
`BASE_URL=<deployed URL> bash evidence/smoke-unauthenticated.sh`, run once on 2026-12-15 (09:25:44Z to 09:26:56Z). 25 sequential requests; no account, token or data was created. Result: `PASS=25 FAIL=0`.

What this shows: the 12 known routes (`/health` and the 11 API endpoints) respond as expected to anonymous requests, invalid input, and missing or malformed credentials.

What this does **not** show:
- It does not show that authenticated operations work end to end. Protected endpoints were only checked for rejection (401).
- A 404 from `/api/does-not-exist` does not prove the deployed app has no other endpoints. The route list comes from the source at two commits; the deployed app was not enumerated.
- The exact commit of the deployed source is **unverified**. The image tag is `azd-deploy-<timestamp>`, and the active revision was created 2026-12-11T11:08:49Z.

### Deployed URL
The domain is redacted throughout this repository (see Piece 4), so it is not recorded here. An authorized reviewer can obtain it from the Azure subscription with `az containerapp show -n quotes-api -g thinkschool-rg --query properties.configuration.ingress.fqdn -o tsv`, or from the owner's azd environment (`azd env get-value SERVICE_QUOTES_API_URI`).

## Authenticated testing: not feasible without a change
Checked read-only against the deployed container app (environment variable names and three non-secret values; no secret values were read):
- `ASPNETCORE_ENVIRONMENT=Production`. The only user-creation code is a Development-only seed, and no `SeedUser__*` variables are set.
- No `EntraId__*` variables are set, so Entra ID is not enabled in the deployed app (inferred from the absent overrides and the source default).
- There is no registration endpoint, and no existing test account is known.

Authenticated success paths would need either a user created in the deployed database (a configuration change, a direct database write, or a redeploy) or Entra ID enabled plus an interactive sign-in by the account owner. All of these need the owner's decision. These paths are covered only by the local integration suite.

## Observed and inferred
- **Observed:** the first request took 53.8 s at the client, while server-side durations in Application Insights were all small. A failed login for an unknown account took 9.9 s at the client and 9,876 ms server-side. Every smoke request appeared in Application Insights `requests` with the same status codes; there were 85 traces and no exceptions in the window (query and results: `evidence/05-appinsights-query.md`).
- **Inferred, not measured:** the 53.8 s is a scale-from-zero start (`minReplicas: 0`); the 9.9 s is the deliberate dummy password hash on a 0.25 vCPU container.

## Risks (documented, not observed in this run)
- **SQLite durability:** the connection string is `Data Source=/tmp/quotes.db`. Data would not survive a container restart or revision change. This was not tested; it is a documented risk.
- **Single replica** (`maxReplicas: 1`): no redundancy, and SQLite cannot be shared across replicas.
- **Deployed vs repository version:** because the deployed commit is unverified, the deployed app may differ from `origin/main`.
- **Polly resilience (Piece 6):** `AddQuotesResilience` is not connected to any production outbound `HttpClient`, so it protects nothing in the deployed app. It is tested locally only.
- **Tracing:** only requests and traces were queried. Dependency spans and cross-record correlation were not checked.

## Reflection
`reflection.md` is a transcription of the handwritten original with four paragraphs added to answer the assessment questions (marked in the file). The scanned PDF is not committed. The mapping to the four questions is in `evidence/04-reflection-requirement-mapping.md`. Verified against existing evidence: N+1 — Piece 1 (`Day5/piece1/DIAGNOSIS.md`, `evidence/before-analysis.txt`, `after-analysis.txt`) shows 51 database spans before the fix and 1 after. Polly — Piece 6 (`Day5/piece6/README.md`, `evidence/01-retry-logs.txt`, `04-mutation-checks.txt`) documents the jitter assertion that was flaky by design, found by mutation checks and replaced by a mean-over-100-runs test. Piece 6 does not record that AI wrote the original test; that attribution is the author's statement.

## Email confirmation
- **Original reflection:** the author confirms sending it by email on 12 December 2026 at 08:14 AM, with the text in the email body and no PDF attachment. The assessment does not require an attachment. The subject line used was "Kavin.V week - 1 Reflection", which differs slightly from the required "Kavin V week-1 reflection". The confirmation does not name the recipient, so delivery to sai@zpqv.com is the author's statement and is not independently evidenced here.
- **Evidence:** this is a self-reported confirmation. No email screenshot or address is stored in the repository, by choice, to avoid personal data.
- **Revised reflection (this attempt):** the 572-word version in `reflection.md` (the original text plus four answers) is **not** claimed to have been emailed. The version emailed on 12 December is the original; its exact wording was not compared with `reflection.md`.

## Verification commands
```bash
BASE_URL=https://<deployed-host> bash Day5/piece7/evidence/smoke-unauthenticated.sh
```
