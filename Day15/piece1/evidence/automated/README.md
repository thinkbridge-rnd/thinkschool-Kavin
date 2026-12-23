# Automated evidence (Phase 3)

All files are real output with ANSI colours stripped. Local runs only; no GitHub CI run exists for this work. No tokens or passwords appear (test tokens are fake placeholders).

| File | What it is |
|---|---|
| `angular-baseline-before-changes.txt` | Existing suite before any change: 8 files, 303 tests passed |
| `angular-focused-interceptor-tests.txt` | New and touched specs: 6 files, 86 tests passed |
| `angular-full-suite.txt` | Whole suite after changes: 14 files, 389 tests passed (303 + 86 new) |
| `angular-production-build.txt` | `ng build --configuration production`, no warnings or errors |
| `characterization-rerun.txt` | The unchanged Node real-API test against a fresh isolated API: 13 of 13 passed |

Ordering evidence is in `../review/`.

## Commands (from `Day13/piece1/quotes-ui`, Node 24)

```powershell
npm ci
npx ng test --watch=false                                   # full suite
npx ng test --watch=false --include='src/app/http/**/*.spec.ts' `
  --include='src/app/auth/auth.interceptor.spec.ts' `
  --include='src/app/quotes/quotes-explorer.http.spec.ts' `
  --include='src/app/quotes/dev-paging.spec.ts'            # focused
npx ng build --configuration production
```

Characterization re-run: start the isolated API and run the test exactly as in `../contract/README.md`.
