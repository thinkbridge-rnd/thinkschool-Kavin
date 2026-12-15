# M7 experiment summary (2026-12-15)

Question: is the `IsEncrypted` guard in `UnvalidatedJwtReader.TryReadIssuer` redundant for the resolved IdentityModel version and the existing contract test?

Setup: temporary detached worktree of `01abec0` in a scratch folder, removed afterwards. Only `Quotes.Tests.Unit` was restored, built (Release) and run, filtered to `UnvalidatedJwtReaderTests`. No existing test was modified. A temporary probe test file existed only in the scratch copy and was deleted before the mutation.

| Step | Result |
| --- | --- |
| Resolved `Microsoft.IdentityModel.JsonWebTokens` | 8.19.2 |
| Baseline `UnvalidatedJwtReaderTests` | Passed 26 of 26, 0 failed |
| Library behavior for a real JWE (same construction as the contract test: A256KW, A128CBC-HS256, `Issuer` set in the descriptor) | `CanReadToken=True`, `IsEncrypted=True`, `Issuer=""` (empty, not null), 5 parts, 0 claims |
| Mutation (only change, `git diff` 1 line) | `if (jwt.IsEncrypted)` replaced by `if (false)` at `UnvalidatedJwtReader.cs:44` |
| Mutant compiled | Yes: compiler warning CS0162 "Unreachable code detected" at `UnvalidatedJwtReader.cs(45,17)`; `QuotesApi.dll` hash changed (`b82237df...` to `f6aa5781...`) |
| Mutated `UnvalidatedJwtReaderTests` | Passed 26 of 26, 0 failed: **M7 survived** (the encrypted-token contract test ran against the mutant) |
| Restoration | File SHA-256 prefix `d21ba15f0d88c0b6` before and after; `git status` clean; rebuilt `QuotesApi.dll` hash back to `b82237df...`; tests 26 of 26 again |
| Cleanup | Scratch worktree removed and pruned |

Why it survives: with the guard bypassed, a JWE has an empty `Issuer`, so the next check (`string.IsNullOrEmpty`) returns `false` and no issuer is routed.

Limitations:
- Verified only for IdentityModel 8.19.2, this one token shape (AES256KW key wrap, A128CBC-HS256) and the existing contract test. Not universally equivalent.
- One empty-issuer outcome was observed for a token whose `iss` is in the encrypted payload; a JWE that carries `iss` in its unencrypted header was not tested.
- Only the unit-level reader was exercised; no end-to-end request with a real JWE and no other mutation was run. The full suite and CI were not run.
- The probe's exact code is not preserved; the observed output above is.
