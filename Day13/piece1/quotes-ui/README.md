# quotes-ui

Angular 21 (standalone, zoneless, signals) Quotes Explorer. It lists quotes from the Quotes API and filters them in the browser. The full write-up, evidence and verification record are in the [Piece 1 README](../README.md) and [VERIFICATION.md](../VERIFICATION.md).

## Requirements
Node 24 and npm 11. The Quotes API on `http://localhost:5171` for real data (`dotnet run --project QuotesApi/QuotesApi.csproj --launch-profile http` from the repository root).

## Commands (run in this folder)
| Task | Command |
|---|---|
| Install exact locked versions | `npm ci` |
| Dev server on http://localhost:4200 | `npx ng serve` |
| Production build (output in `dist/`) | `npx ng build --configuration production` |
| Tests, once, no watch | `npx ng test --watch=false` |

`/api` calls are proxied by `proxy.conf.json` to `http://localhost:5171`. To use another backend, pass your own file: `npx ng serve --port 4201 --proxy-config ../evidence/manual/proxy.5181.json` (see the Piece 1 README, section 8, for the 12-quote setup).

Tests use `HttpTestingController` and jsdom, so they need no backend or browser. The GitHub Actions workflow `.github/workflows/day13-angular.yml` runs install, build and tests with the same commands.
