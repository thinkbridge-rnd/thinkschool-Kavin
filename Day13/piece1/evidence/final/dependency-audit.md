# Dependency audit (npm 11.20.0, 2026-12-21, local)

Commands: `npm audit`, `npm audit --omit=dev`, `npm audit --json` (raw outputs: `audit-before*.txt/json`, `audit-after*.txt/json`).
Run against the committed `package.json` / `package-lock.json` after `npm ci`.

## Result
| | Before | After |
|---|---|---|
| `npm audit` (all) | 16 (15 moderate, 1 high) | 16 (15 moderate, 1 high) |
| `npm audit --omit=dev` (production) | 0 | 0 |

**No dependency changes were made**, so "before" and "after" are identical (`package.json` and `package-lock.json` are unchanged). I found no compatible fix: `npm audit fix --dry-run` changed nothing, and every remaining fix needs a breaking change. Not suppressed, not forced.

## Findings (all dev/build tooling, none in the production dependency tree)
Source: `audit-before.json`. "Fix" is what npm reports; none is available within Angular 21.

| Package (chain) | Severity | Direct? | Advisory type | npm-reported fix |
|---|---|---|---|---|
| `tar` <=8.0.1 (via `@angular/cli` > `pacote` > `@npmcli/run-script` > `node-gyp`) | high | transitive | symlink/path containment, sync extraction (4 advisories) | `tar` 8.x is a major bump; current 7.5.24 is the newest 7.x |
| `glob` <=14.0.5 (via `pacote`, `cacache`) | moderate | transitive | `ignore` pattern limits/bypass | needs glob 14+ (major) |
| `minimatch` 7.0.0-11.0.7 (via `glob`, `ignore-walk`, `@tufjs/models`) | moderate | transitive | ReDoS-style amplification | major |
| `semver` 7.0.0-7.8.5 (via `@angular/build`, `@angular/cli`) | moderate | transitive | ReDoS | major |
| `css-what` > `css-select` > `beasties` (via `@angular/build`) | moderate | transitive | CSS parser stack/ delimiter issues | `@angular/build@22.3.2` (Angular 22, major) |
| `pacote`, `npm-packlist`, `ignore-walk`, `sigstore`, `@sigstore/tuf`, `tuf-js`, `@tufjs/models` (via `@angular/cli`) | moderate | transitive | inherit the above | npm suggests `@angular/cli@9.0.7` (a downgrade; not valid) |
| `@angular/build`, `@angular/cli` | moderate | **direct** (devDependencies) | inherit the above | `@angular/build@22.3.2` / see above |

Already on the newest 21.x: `@angular/cli` and `@angular/build` 21.2.34, `@angular/core` 21.2.28 (`npm view`). Fixing these means moving to Angular 22 or waiting for a 21.x patch.

## Risk assessment
- Nothing here is installed in the production bundle: `--omit=dev` reports 0 and the built output contains only the app, Angular and rxjs.
- The findings sit in tools that run on a developer machine or CI runner (installing packages, bundling, inlining CSS). Exposure depends on feeding them untrusted input (for example unpacking an untrusted tarball). I did not test exploitability.
- `npm ci` also prints `npm warn deprecated glob@13.0.7` (same root cause).
- I did not use `overrides` to force newer majors of transitive tools: that would change the Angular CLI's internal dependencies without testing support, and the task excluded forced fixes.
