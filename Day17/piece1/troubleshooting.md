# Troubleshooting and agent mistakes

## Kavin's manual findings (before the agent)
1. Production quotes request returned 404: relative `/api` has no proxy in production -> fixed with `environment.apiBaseUrl` (BFF origin).
2. Local BFF returned 503 without Azure identity -> expected; the BFF now fails closed (no anonymous or secret fallback).
3. Anonymous GET 200 is not Managed Identity evidence -> proof uses validated claims (managed-identity.md).
4. The original identity only had `AcrPull` (Azure RBAC) -> a separate Entra app role assignment was needed.
5. The Entra API had only the delegated scope `Quotes.Write` until `Quotes.Read` was added.

## Real mistakes or wrong assumptions by the agent (found and corrected)
| # | What went wrong | How it was caught | Fix |
|---|---|---|---|
| 1 | Assumed `az acr build` (ACR Tasks) would build the BFF image | `TasksOperationsNotAllowed` from Azure | Started Docker Desktop, built and pushed locally; CI builds on the runner |
| 2 | First backend image (`day17-1`) was published without `-r linux-musl-x64` although the base image is Alpine (SQLite native library mismatch risk) | Re-read the csproj comment before deploying | Rebuilt as `day17-2` with the musl runtime; `day17-1` was never deployed |
| 3 | Marked the new `/api/service/quotes` endpoints retry-safe | Existing test `RetrySafeMarker_IsOnExactlyTheVerifiedEndpoints...` failed | Removed the marker (the allow-list is a reviewed contract); did not edit the test |
| 4 | Git Bash rewrote `/subscriptions/...` resource IDs into Windows paths in `az` commands | `--registry-identity must be an identity resource ID` | Re-ran with `MSYS_NO_PATHCONV=1` |
| 5 | Removed `QuotesExplorer.reload()` as "unused" when moving the refresh button | Angular compile error: the template still calls it after a quote is created | Restored it |
| 6 | A shell test used `/nowhere`, but the test router has no wildcard route | `NG04002` in the test run | Dropped that case |
| 7 | Relied on `disabled` alone to stop duplicate refresh requests | Real-browser check: two synchronous clicks can arrive before the disabled attribute renders | Added a `refreshing()` guard in `App.refresh()` and a test; mutation check confirmed |
| 8 | Hero-mark LCP and SEO gaps were not noticed until Lighthouse ran | Lighthouse SEO 82 | Added meta description, robots.txt |
| 9 | Assumed the SEO and cache tweaks would reach the performance target | Median mobile 77 after them | Read the LCP breakdown (client render delay), then prerendered |
| 10 | After enabling prerender, assumed `swa deploy` would work, but the build had no root `index.html` (`/` is a redirect) | Deploy binary: "Failed to find a default file"; my first command filtered the output and I tested the old site | Prerendered the empty path too; read the deploy output before testing the live site |
| 11 | The latest `@angular/ssr` is 22.x and would not match Angular 21 | Checked versions before installing | Pinned `@angular/ssr@21.2.34` and `platform-server@21.2.28` |
| 12 | Configured the OIDC federated subject as `repo:thinkbridge-rnd/thinkschool-Kavin:environment:production` | First `deploy` run on `main`: `AADSTS700213 No matching federated identity record` | The org sends immutable-ID subjects (`repo:thinkbridge-rnd@161419152/thinkschool-Kavin@1487878274:environment:production`). Updated the same credential, re-ran the failed job; deploy passed. Only a real token from `main` shows the true subject |

## Other issues
- `docker` daemon was not running at first: started Docker Desktop. The agent was refused permission to stop Docker/WSL afterwards.
- `az network dns zone list` failed because `Microsoft.Network` is not registered; `az resource list` shows 0 DNS zones.
- Long heredocs in the Bash tool failed on quoting; files were written with the Write tool instead.
