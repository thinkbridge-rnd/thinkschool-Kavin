# Day 4 Piece 7 - Configuration done right

**Evidence status.**
- **Local:** every figure below is local (Windows 11, Docker Desktop, SDK 10.0.404 running on runtime **10.0.16**, 2026-12-10). The final run in section 8 used the patched runtime.
- **Not done:** the change is not committed, no GitHub Actions run has been made for it, and nothing was deployed. **No CI or production deployment result is claimed.**

## Mentor note

- **Already in place (verified, reused):**
  - `JwtOptions` bound from the `Jwt` section;
  - seven validation rules with `ValidateOnStart`;
  - `IOptions<JwtOptions>` in `TokenService` and the internal JwtBearer setup;
  - no signing key in any committed file.
- **Added in the first pass:**
  - `init`-only options;
  - upper bounds on token lifetimes (`int.MaxValue` days used to pass validation and then break login);
  - `AddJwtOptions(...)`, so the real registration is testable;
  - tests for precedence, binding, validation, the three Options interfaces and reload safety.
- **Copilot review (CHANGES REQUIRED, 4 findings):** all resolved (section 1).
  - Invalid settings now stop the app **before** it creates or migrates the database.
  - The configuration tests now use a test-owned User Secrets sandbox and exact environment variable restoration.
- **Tests (local, Release, Docker):**
  - 673 passed, 0 failed, 0 skipped: 599 from `main` and 74 new.
  - Line coverage 98.31%, branch coverage 95.7%.
  - All configuration code (`JwtOptions`, `AuthenticationExtensions`, `TokenService`, `Program`) has 100% line and branch coverage.
  - 14 of 14 targeted mutations were detected.
- **Security remediation (approved):** NU1903 is resolved (section 7).
  - `Microsoft.Bcl.Cryptography` 10.0.2 → **10.0.16**.
  - The local runtime is updated from 10.0.15 to **10.0.16**; the host trace confirms the API and the test processes use it.
  - Audit: no vulnerable packages in any of the 5 projects.
  - Build: **0 warnings**, 0 errors.

## 1. Copilot findings and resolutions

| # | Severity | Finding | Resolution | Evidence |
| --- | --- | --- | --- | --- |
| 1 | Medium | `MigrateAsync` ran before `ValidateOnStart`, so invalid JWT settings still created and migrated the database | `Program.cs` calls `IStartupValidator.Validate()` before the migration. This runs the same rules registered with `ValidateOnStart` (Jwt, EntraId, AuthenticationErrors); nothing is duplicated, and `ValidateOnStart` stays, so `app.Run()` still validates | `StartupValidationOrderTests`: 8 invalid cases assert the **database file was never created**, and a valid case asserts it exists with migrations applied. Real API (section 9): invalid settings leave no `evidence.db`; valid settings apply 7 migrations. Mutations F1a and F1b detected |
| 2 | Medium | Test cleanup recursively deleted a folder in the real User Secrets store and cleared `Jwt__SigningKey` instead of restoring it | `UserSecretsSandbox` points `APPDATA` at a new temporary folder, which `PathHelper` reads first. It refuses to write if the resolved path is outside that folder and deletes only that folder. `EnvironmentVariableScope` restores each variable to its exact earlier state (a value, or unset), even when a test fails. Both are used only in the non-parallel `ProcessEnvironmentCollection` | `TestIsolationTests` (7): a pre-existing value is preserved; an absent variable stays absent; cleanup runs when a test throws; unrelated files and the API's own User Secrets file (existence and timestamp only, never read) are unchanged. 3 consecutive runs passed; no leftover folders in `%APPDATA%\Microsoft\UserSecrets` or `%TEMP%`. Mutations F2a–F2e detected |
| 3 | Low | Are the 1–60 minute and 1–90 day limits compatible? | Kept as an **intentional policy change** (approved). All committed values are in range (section 4) | Boundary, extreme and overflow tests (section 4) |
| 4 | Low | Stale Piece 6 status | `Day4/README.md` and `piece6/README.md` updated: PR #19 merged (`6b5b713`, checked in local Git); CI run #40 succeeded with all three jobs (**reported by Kavin**, not re-read here); test and coverage figures remain local; alert configuration verified; firing and email delivery not verified | Documentation diff |

### Final Copilot review: APPROVED WITH LIMITATIONS

No Critical, High or Medium findings remain. One Low finding remained; it is resolved.

| Severity | Finding | Resolution | Evidence (focused, local) |
| --- | --- | --- | --- |
| Low | `ConfigurationPrecedenceTests` created `_contentRoot` in a field initializer, before `_userSecrets`. If creating the sandbox failed, neither the constructor's guard nor `Dispose` ran, so the temporary content folder was left behind | Both resources are now acquired inside the guarded constructor: the content root first, then the sandbox (which changes `APPDATA`) last. On any failure, `Dispose` releases whatever was created. `Dispose` tolerates a missing sandbox or folder. An `internal` constructor that takes the sandbox factory exists only so a test can make creation fail; xUnit uses the public one | `TestIsolationTests.ConfigurationPrecedenceTests_SandboxCreationFails_RemovesTheContentRootItCreated` checks the folder existed when the sandbox failed, is gone afterwards, and that `APPDATA` is unchanged |

**Found during this fix:**
- **What:** 49 empty or test-only folders (`Quotes.Tests.Integration-config-*` and `-usersecrets-*`) were left in `%TEMP%`.
- **Cause:** they were left by the earlier mutation run (18:56–18:57), whose mutants F2c and F2e deliberately broke sandbox cleanup. F2c also leaked a content folder exactly as this Low finding describes.
- **Check:** each of the 18 non-empty folders held only `Microsoft/UserSecrets/<test-only ID>/secrets.json` with one of the two non-secret test values.
- **Cleanup:** those files were deleted by exact path, and the empty folders removed with `rmdir`. Nothing in the developer's real User Secrets store was involved.
- **Result:** after the fix, a focused run leaves 0 folders.

The first-pass cleanup ran before the fix. Afterwards no `quotes-tests*` folder remained in the real User Secrets store; that ID was used only by the test.

## 2. Requirement traceability

| # | Requirement | Implementation | Verified by |
| --- | --- | --- | --- |
| 1 | Precedence: appsettings → appsettings.{Env} → user-secrets (Development) → environment variables → command line | `WebApplication.CreateBuilder(args)` defaults (unchanged) | `ConfigurationPrecedenceTests.Development_EachLaterSourceOverridesTheEarlierOnes` (5 cases, real builder), `Production_DoesNotLoadUserSecretsOrTheDevelopmentFile` |
| 2 | Strongly typed `JwtOptions`, modern C# | `sealed`, `init`, `const`, pattern matching, range slicing | `JwtOptionsValidationTests.AddJwtOptions_ValidSection_BindsEveryProperty`, `..._LifetimesNotConfigured_UsesDefaultsOf15MinutesAnd7Days` |
| 3 | Options-pattern binding | `AuthenticationExtensions.AddJwtOptions` | The same tests, run against the real registration |
| 4 | Inject `IOptions<JwtOptions>` | `TokenService` constructor; JwtBearer `Configure<IOptions<JwtOptions>, ...>` | All existing authentication and refresh-token tests (passing, unchanged) |
| 5 | `IOptions` / `IOptionsSnapshot` / `IOptionsMonitor` | Demonstrated in tests; no production service added | `JwtOptionsLifetimeTests` (8) |
| 6 | Startup validation | 7 rules + `ValidateOnStart`, now also checked before migration | `StartupValidator_*` (unit), `AuthApiTests.Startup_*` (11), `StartupValidationOrderTests` (9) |
| 7 | Secret management | No key in appsettings; user-secrets locally; Key Vault reference through `Jwt__SigningKey` | `CommittedAppSettings_ContainNoSecretValues`, `Production_EnvironmentVariableSuppliesTheSigningKey`, no-leak tests (section 6) |
| - | Reload cannot split signing from validation | `IOptions` in `TokenService` and JwtBearer | `TokenService_SigningKeyReloaded_KeepsSigningWithTheStartupKey` (unit), `AuthApiTests.SigningKeyReloadedAtRuntime_...` (real host) |

## 3. The four requested code samples

### 3.1 `JwtOptions` (`QuotesApi/Services/JwtOptions.cs`)

```csharp
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";
    public const int MinimumSigningKeyBytes = 32; // 256 bits, required for HS256

    // Upper bounds keep access tokens short-lived and refresh tokens bounded. They also
    // keep the expiry arithmetic in TokenService far from DateTime and TimeSpan limits.
    public const int MaxAccessTokenMinutes = 60;
    public const int MaxRefreshTokenDays = 90;

    public string Issuer { get; init; } = string.Empty;
    public string Audience { get; init; } = string.Empty;

    // Base64-encoded random bytes.
    public string SigningKey { get; init; } = string.Empty;

    public int AccessTokenMinutes { get; init; } = 15;

    // Each refresh token, including every replacement, lives this long from when it is issued.
    public int RefreshTokenDays { get; init; } = 7;

    // Decodes the key. Returns null when it is missing or not valid Base64.
    public byte[]? GetSigningKeyBytes()
    {
        if (string.IsNullOrWhiteSpace(SigningKey))
            return null;

        var buffer = new byte[SigningKey.Length];
        return Convert.TryFromBase64String(SigningKey, buffer, out var written)
            ? buffer[..written]
            : null;
    }
}
```

**Why `init` and not `required`:**
- The configuration binder sets `init` properties, as the binding tests show, and afterwards no code can change them.
- `required` only checks object initializers at compile time and does nothing for bound configuration.
- Missing values are caught instead by the startup rules, whose messages name the setting.

### 3.2 Non-secret settings (`QuotesApi/appsettings.json`)

```json
  "Jwt": {
    "Issuer": "QuotesApi",
    "Audience": "QuotesApi.Clients",
    "AccessTokenMinutes": 15,
    "RefreshTokenDays": 7
  },
```

### 3.3 DI registration (`QuotesApi/Extensions/AuthenticationExtensions.cs`)

```csharp
    public static OptionsBuilder<JwtOptions> AddJwtOptions(
        this IServiceCollection services,
        IConfiguration configuration) =>
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .Validate(options => !string.IsNullOrWhiteSpace(options.SigningKey),
                "Jwt:SigningKey is missing. Set it with User Secrets or the Jwt__SigningKey environment variable.")
            .Validate(options => string.IsNullOrWhiteSpace(options.SigningKey) || options.GetSigningKeyBytes() is not null,
                "Jwt:SigningKey must be Base64-encoded.")
            .Validate(options => options.GetSigningKeyBytes() is not { Length: < JwtOptions.MinimumSigningKeyBytes },
                $"Jwt:SigningKey must decode to at least {JwtOptions.MinimumSigningKeyBytes} bytes (256 bits).")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Issuer), "Jwt:Issuer is required.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Audience), "Jwt:Audience is required.")
            .Validate(options => options.AccessTokenMinutes is > 0 and <= JwtOptions.MaxAccessTokenMinutes,
                $"Jwt:AccessTokenMinutes must be between 1 and {JwtOptions.MaxAccessTokenMinutes}.")
            .Validate(options => options.RefreshTokenDays is > 0 and <= JwtOptions.MaxRefreshTokenDays,
                $"Jwt:RefreshTokenDays must be between 1 and {JwtOptions.MaxRefreshTokenDays}.")
            .ValidateOnStart();
```

The same rules are run before the migration in `Program.cs` (Finding 1):

```csharp
app.Services.GetRequiredService<IStartupValidator>().Validate();
```

### 3.4 Service injection (`QuotesApi/Services/TokenService.cs`)

```csharp
    public TokenService(IOptions<JwtOptions> options, IClock clock)
    {
        _options = options.Value;
        _clock = clock;

        // Startup validation has already checked that the key exists and is long enough.
        var key = new SymmetricSecurityKey(_options.GetSigningKeyBytes());
        _signingCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
    }
```

## 4. Token lifetime policy (Finding 3)

| Setting | Accepted | Rejected at startup (tested) |
| --- | --- | --- |
| `Jwt:AccessTokenMinutes` | 1–60 (default 15) | 0, -1, 61, `int.MaxValue`, `int.MinValue` |
| `Jwt:RefreshTokenDays` | 1–90 (default 7) | 0, -7, 91, `int.MaxValue`, `int.MinValue` |
| Either | - | `fifteen`, `1.5`, `2147483648`, `-2147483649`: the binder fails with a message naming the setting |

- **Expiry arithmetic:** checked at both boundaries (1/1 and 60/90). The access token's `exp` equals the clock time plus the configured minutes, and `RefreshTokenLifetime` equals the configured days.
- **Compatibility checked in the repository:**
  - `appsettings.json` (15 / 7);
  - `appsettings.Development.json` (no `Jwt` section);
  - `launchSettings.json` (no `Jwt` values);
  - both test factories (15);
  - the API README demonstration (`Jwt__AccessTokenMinutes = '1'`);
  - local User Secrets (key names only: no lifetime keys);
  - local environment (no `Jwt*` variables).

  The repository has no deployment templates (no Bicep, Dockerfile or pipeline deploy step).
- **Intentional policy change:** a deployment configured above 60 minutes or 90 days now fails at startup with a clear message. **Live deployment compatibility was not verified.**

## 5. Configuration precedence and the Options interfaces

Later sources override earlier ones **key by key**.

| Order | Source | Loaded | Example |
| --- | --- | --- | --- |
| 1 | `appsettings.json` | always | `"AccessTokenMinutes": 15` |
| 2 | `appsettings.{Environment}.json` | if present | `"AccessTokenMinutes": 5` |
| 3 | User Secrets | Development only | `dotnet user-secrets set "Jwt:AccessTokenMinutes" "10"` |
| 4 | Environment variables | always | `Jwt__AccessTokenMinutes=30` (`__` replaces `:`) |
| 5 | Command line | always | `dotnet run -- --Jwt:AccessTokenMinutes=20` |

| | `IOptions<T>` | `IOptionsSnapshot<T>` | `IOptionsMonitor<T>` |
| --- | --- | --- | --- |
| Lifetime | Singleton | Scoped (per request) | Singleton |
| Value computed | Once | Once per scope | Again after each change |
| Sees reload | Never (restart) | New scopes only | Yes: `CurrentValue`, `OnChange` |
| In a singleton | Yes | **No** (rejected by scope validation; tested) | Yes |
| Invalid reload | Keeps the validated startup value | New scopes throw | `CurrentValue` throws; listeners not notified (tested) |

**Why JWT uses `IOptions`:**
- JwtBearer caches its validation parameters. A monitor-driven `TokenService` would therefore issue tokens the API rejects after a key reload (mutation M7).
- Reloading both at once would immediately invalidate every outstanding token.

## 6. Security and secret management

**Local development (outside the repository; the key is never printed):**

```powershell
$key = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
dotnet user-secrets set "Jwt:SigningKey" $key --project QuotesApi | Out-Null
Remove-Variable key
```

**Production (intended host: Azure App Service). Documented only; not deployed or verified live:**
1. Store the key as a Key Vault secret, for example `jwt-signing-key`. `az keyvault secret set --file` keeps it off the command line.
2. Enable the app's managed identity and grant it **Key Vault Secrets User** on that secret only (RBAC vault, as in Piece 6).
3. Add the app setting `Jwt__SigningKey` = `@Microsoft.KeyVault(SecretUri=https://<vault>.vault.azure.net/secrets/jwt-signing-key/)`. App Service resolves the reference and passes the value to the app as an environment variable (source 4 above).
4. **Rotation:** App Service re-fetches unversioned references on its own schedule, but the API reads the key **once at startup** (`IOptions`). Rotate deliberately: update the secret, then restart the app.
   - All outstanding access tokens (at most 60 minutes old) become invalid. Clients recover by refreshing, because refresh tokens are random values stored as hashes and do not depend on the signing key.
   - Overlapping keys (`kid`) are not implemented.

**Leak review:**
- Validation messages name the setting, never its value. Tests check that neither a 31-byte key nor a malformed key appears anywhere in the full exception text.
- `SigningKey` is a string, so the binder never converts it and never quotes it.
- Binder conversion errors quote only the offending non-secret value, such as `2147483648`.
- `Logs_NeverContainPasswordsHashesSigningKeyOrTokens` still passes.
- No credentials are in committed files (tested).

## 7. Dependency vulnerability: NU1903 (resolved)

| Item | Finding |
| --- | --- |
| Advisory | GHSA-jhxf-6qff-p2jg / CVE-2026-128145, **High** (CVSS 3.1 7.5). Denial of service: crafted JSON or CBOR input can consume excessive CPU |
| Confirmed from | GitHub advisory page; Microsoft's `release-metadata/10.0/releases.json` (10.0.16, 2026-12-08, `security: true`, lists CVE-2026-128145); NuGet registration data (10.0.2 and 10.0.15 flagged with this advisory; 10.0.16 has none) |
| Affected / patched | `>= 10.0.0, <= 10.0.15` → **10.0.16**. Covers `Microsoft.Bcl.Cryptography`, `System.Text.Json`, `System.Formats.Cbor` and the .NET runtime packages |
| How the vulnerable package came in | Transitive: `JwtBearer 10.0.15` → `Microsoft.IdentityModel.*` 8.19.2 → `Bcl.Cryptography 10.0.2`; and `EFCore.SqlServer 10.0.16` → `Microsoft.Data.SqlClient 6.1.8` → `IdentityModel.*` 8.19.2 → the same |
| Why no upstream upgrade | The latest `Microsoft.IdentityModel.Tokens` (8.25.0) still declares `>= 10.0.2` |
| **Package fix** | Direct reference `Microsoft.Bcl.Cryptography` **10.0.16** in `QuotesApi.csproj`, with a comment saying when to remove it. Its `net10.0` build has no dependencies, so no other package changed. All 5 projects resolve 10.0.16 |
| Other affected packages | `System.Text.Json`, `System.Formats.Cbor` and `System.Formats.Asn1` are not NuGet packages anywhere in the graph; the shared framework provides them, so the runtime update covers them |
| **Runtime fix** | Installed by Kavin with administrator rights: `winget install` of `Microsoft.DotNet.Runtime.10` and `Microsoft.DotNet.AspNetCore.10` **10.0.16** (official packages, side by side; nothing uninstalled) |
| Runtime before / after | `Microsoft.NETCore.App` and `Microsoft.AspNetCore.App` 10.0.15 → **10.0.16**; host 10.0.15 → 10.0.16. 10.0.15 is still installed but no longer chosen: the default roll-forward picks the latest patch |
| Runtime actually used | The host trace (`COREHOST_TRACE`) shows `Chose FX version [C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.16]` and only 10.0.16 paths for the API, `Quotes.Tests.Unit` and `Quotes.Tests.Integration` |
| Audit after the fix | `dotnet list QuotesApi.slnx package --vulnerable --include-transitive`: *no vulnerable packages* for all 5 projects |
| Build | Clean, `--no-incremental` Release: **0 warnings, 0 errors** (previously 10 NU1903 warnings) |
| CI | Unchanged: `setup-dotnet` with `10.0.x` resolves the latest 10.0 SDK, which Microsoft's metadata lists as 10.0.405 (runtime 10.0.16). **Not confirmed on a runner yet**: no CI run for this branch |
| Not patched | `Microsoft.WindowsDesktop.App` 10.0.15 is still installed. The project does not use it |

## 8. Tests and coverage (local, Release, Docker, after `dotnet clean`)

Final run: restored source after all mutations, with `Microsoft.Bcl.Cryptography` 10.0.16 and runtime 10.0.16. Mutations were not repeated, because no application logic changed after them. The commands mirror CI:
- `dotnet build --no-incremental`;
- each project with `--collect:"XPlat Code Coverage" --blame-hang-timeout 5m --blame-hang-dump-type none`;
- `check_trx.py`, ReportGenerator 5.6.3 and `check_coverage.py 70`.

| Project | `main` | After | Wall time |
| --- | --- | --- | --- |
| Quotes.Tests.Unit | 185 | 226 (+41) | 8 s |
| Tests.Domain | 29 | 29 | 8 s |
| Quotes.Tests.Integration (SQLite) | 366 | 399 (+33) | 30 s |
| Quotes.Tests.SqlServer (SQL Server 2022, Testcontainers) | 19 | 19 | 64 s |
| **Total** | **599** | **673**, 0 failed, 0 skipped (TRX: executed = passed for all 4) | 117 s including build |

- **Coverage:**
  - QuotesApi line coverage is **98.31%** (2670 of 2716); `main` had 98.30% (2666 of 2712).
  - Branch coverage is **95.7%** (318 of 332); `main` had 314 of 328.
  - The 70% gate passed; the script prints 98.30% because it rounds down.
- **Configuration-specific:** `JwtOptions`, `AuthenticationExtensions`, `TokenService` and `Program`: line-rate 1 and branch-rate 1.
- **Build:** **0 warnings, 0 errors** (section 7).
- **New tests by file:**
  - `JwtOptionsValidationTests` (33);
  - `JwtOptionsLifetimeTests` (8);
  - `ConfigurationPrecedenceTests` (10);
  - `AuthApiTests` (+7);
  - `StartupValidationOrderTests` (9);
  - `TestIsolationTests` (7).

**Focused results after the final Low-finding fix** (local, Release, runtime 10.0.16; the full suite was **not** re-run locally, and GitHub CI will run it):

| Run | Result |
| --- | --- |
| Configuration, isolation, startup-order and `AuthApiTests` (63 tests) | 63 passed, 3 consecutive runs, then once more after cleaning `%TEMP%`; 0 folders left |
| All of Quotes.Tests.Integration | **400 passed** (399 + 1 new), 0 failed, 0 skipped |
| All of Quotes.Tests.Unit | 226 passed, 0 failed, 0 skipped |
| Build | 0 warnings, 0 errors |
| Tests.Domain (29) and Quotes.Tests.SqlServer (19) | Not re-run; their code is unchanged since the full run above |

Expected suite total: **674** (673 + 1). It has not been verified as a single full run.

**Targeted mutations: 14 of 14 detected** (not repeated after the Low fix, which changed test code only). Each was applied to a scratchpad-backed copy and restored byte-for-byte.

| # | Mutation | Detected by |
| --- | --- | --- |
| M1–M7 | First pass: lifetime bounds removed or off by one, `ValidateOnStart` removed, key minimum 31, Audience rule removed, `>= 0`, `TokenService` on `IOptionsMonitor` | Unit configuration tests; real-host reload test (M7) |
| F1a | Pre-migration `Validate()` call removed | 8 `StartupValidationOrderTests` (database file created) |
| F1b | Call moved after the migration | The same 8 |
| F2a | Scope restores variables as unset | 3 isolation tests |
| F2b | Scope records the latest value, not the original | 1 |
| F2c | Sandbox does not redirect `APPDATA` | 13: the sandbox's path guard refuses to write, so the real store is untouched |
| F2d | Sandbox does not restore `APPDATA` | 2 |
| F2e | Sandbox does not delete its folder | 2 |

## 9. Practical evidence (real API, Release build)

The API was run with:
- `ASPNETCORE_ENVIRONMENT=Production` (no User Secrets);
- the build output as content root;
- `ConnectionStrings__DefaultConnection` pointing at a scratchpad `evidence.db`;
- a random port.

Keys were generated in memory and never printed.

| Run | Settings | Result | Database |
| --- | --- | --- | --- |
| A | appsettings.json only | `OptionsValidationException: Jwt:SigningKey is missing. ...` | **not created** |
| B | Random 32-byte key, `Jwt__AccessTokenMinutes=61` | `OptionsValidationException: Jwt:AccessTokenMinutes must be between 1 and 60.` | **not created** |
| C | Random 32-byte key | `Now listening on: ...` | created, 7 migrations applied |

The first pass also showed command-line precedence: `Jwt__AccessTokenMinutes=61` with `--Jwt:AccessTokenMinutes=30` started normally.

## 10. Known limitations

- **NU1903 resolved locally:** package 10.0.16 and runtime 10.0.16. Not yet confirmed: the CI runner's runtime (no run yet), and any production host's runtime. A deployment must run on 10.0.16 or later.
- **Temporary security pin:** the direct `Microsoft.Bcl.Cryptography` reference should be removed once `Microsoft.IdentityModel` requires `>= 10.0.16`.
- **Lifetime limits are new policy:** older deployments configured above them will fail at startup. No live deployment was checked.
- **Key rotation needs a restart and logs users out of access tokens.** There is no `kid` / multi-key support.
- **Startup validators run twice on valid settings:** once before the migration, once in `app.Run()`. Options are cached, so the second run is cheap.
- **Other startup code was not reordered:** only database work was moved behind validation. Azure Monitor (off by default) was not reordered: when enabled, it reads its Key Vault secret when its options are first resolved, and this piece did not re-check that timing against the new validation step.
- **`APPDATA` redirection:** the User Secrets tests change `APPDATA` for the test process, only inside the non-parallel collection, and restore it.
- **Local evidence only:** no CI run or production deployment for this piece. The Key Vault reference flow is documented, not exercised.

## 11. Verification commands

```bash
dotnet clean QuotesApi.slnx -c Release
dotnet build QuotesApi.slnx -c Release --no-incremental
dotnet test QuotesApi.slnx -c Release --no-build --blame-hang-timeout 5m --blame-hang-dump-type none
dotnet test QuotesApi/Quotes.Tests.Integration -c Release --filter "FullyQualifiedName~StartupValidationOrderTests|FullyQualifiedName~TestIsolationTests|FullyQualifiedName~ConfigurationPrecedenceTests"
dotnet list QuotesApi/QuotesApi.csproj package --vulnerable --include-transitive
```

## 12. Interview questions

1. **Why is `IStartupValidator.Validate()` called before the migration when `ValidateOnStart` already exists?** `ValidateOnStart` runs inside `app.Run()` (`Host.StartAsync`). Top-level code before that, such as `MigrateAsync`, runs first. Calling the validator early reuses the same rules without duplicating them.
2. **Why does `TokenService` use `IOptions` instead of `IOptionsMonitor`?** Signing and validation must use the same key, and JwtBearer caches its validation parameters. Mutation M7 shows a monitor-based service breaks this.
3. **How do the configuration tests avoid damaging a developer's machine?** They use a temporary User Secrets root (through `APPDATA`) with a path guard, restore each variable's exact earlier state, and run in a non-parallel collection.
4. **How was NU1903 fixed without suppressing it?** No IdentityModel version requires the patched package, so a top-level reference raised the transitive minimum to 10.0.16. The runtime was updated too, because `System.Text.Json` comes from the shared framework, not from NuGet.
5. **Why can't a singleton take `IOptionsSnapshot<T>`?** It is scoped; capturing it would freeze one request's values. DI scope validation rejects it.
