# Agent brief (summary)

The full prompt is not copied here. The brief asked Claude Code to complete Day 17 end to end using the existing
Azure infrastructure, with these rules: no fabricated evidence, no secrets, no paid upgrades or purchased
domains, no merge, work only on `day17-piece1-azure-swa`, `Quotes.Read` must never grant write access.
A second message added: move the refresh button into the navbar.

## Manual work done by Kavin before the agent started
- Production relative `/api` URLs returned 404 because the dev proxy does not exist in production.
- Local BFF returned 503 without Azure identity.
- An anonymous GET returning 200 is not evidence of Managed Identity.
- The original identity (`id-quotes-api`) only had Azure RBAC `AcrPull`.
- The Entra API had the delegated scope `Quotes.Write` but no app roles until `Quotes.Read` was created.
- Created SWA, deployed it manually, wrote the first BFF Program.cs, measured direct API 58 ms vs local BFF 107 ms (single measurements).

## Agent work
See README.md. Agent mistakes found and corrected are in troubleshooting.md.
