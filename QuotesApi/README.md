# Quotes API

An ASP.NET Core Minimal API for storing quotes and grouping them into collections. It uses .NET 10, EF Core, and SQLite.

## Quote API

| Request | JSON body | Success |
| --- | --- | --- |
| `POST /api/quotes` | `{"author":"Ada","text":"Small steps count."}` | `201 Created` with the quote. **Needs a token.** |
| `GET /api/quotes?page=1&size=10` | None | `200 OK` with the active quotes on that page |
| `GET /api/quotes/{id}` | None | `200 OK` with the quote |
| `DELETE /api/quotes/{id}` | None | `204 No Content`. **Needs a token.** |

`GET /health` (and `HEAD`) is an anonymous liveness probe for the container. It returns `200 OK` with the text `Healthy`, does not use the database, returns no data, and answers other methods with `405`. It is not under `/api` and needs no token.

`POST` and `DELETE` need an `Authorization: Bearer <access_token>` header (see [Authentication](#authentication)). Without a valid token they return `401 Unauthorized` before the request body is read. The `GET` endpoints are public.

A quote is returned as `{"id":1,"author":"Ada","text":"Small steps count."}`.

`Quote` is a rich domain entity. The only way to create one is `Quote.Create(author, text)`. It trims both values, then checks that the author has 1 to 200 characters and the text has 1 to 1000 characters. It returns either the quote or every broken rule. The endpoint turns those errors into a `400` validation problem keyed by `author` and `text`. The text cannot change after creation.

Deleting a quote is a soft delete. `Quote.Delete()` sets `IsDeleted`, and the row stays in SQLite. A global EF Core query filter hides deleted quotes from every query, including pagination and the check that runs before a quote is added to a collection. A deleted quote returns `404`, and deleting it again also returns `404`. `IsDeleted` is not part of the JSON response.

The `AddQuoteSoftDelete` migration adds `IsDeleted` with a default of `false`, so every existing quote stays visible. The model has no `HasMaxLength` for author or text: SQLite does not enforce column lengths, and changing a column in SQLite makes EF Core rebuild the whole table. `Quote.Create` enforces the limits for new quotes only.

The rules are checked only when `Quote.Create` builds a new quote. Neither the migration nor EF Core checks rows that are already in the database. EF Core loads every row through the private constructor, which does no validation. A historical row that breaks today's rules, for example text longer than 1000 characters, is therefore returned by `GET` unchanged and can still be deleted. Nothing guarantees that every stored quote meets the current limits.

Two simultaneous `DELETE` requests for the same quote can both return `204`. Each request loads the quote before the other saves, and each saves `IsDeleted = true`, which succeeds twice. Before soft deletion the second hard delete affected no rows, EF Core raised a concurrency error, and the API returned `409`. The final state is the same either way: the quote is deleted. Quote has no concurrency token, because this behaviour is acceptable for a soft delete.

## Collection API

| Request | JSON body | Success |
| --- | --- | --- |
| `POST /api/collections` | `{"name":"Motivational Quotes"}` | `201 Created` with the collection |
| `GET /api/collections/{id}` | None | `200 OK` with the collection and its items |
| `POST /api/collections/{id}/items` | `{"quoteId":2}` | `200 OK` with the updated collection |
| `DELETE /api/collections/{id}/items/{quoteId}` | None | `204 No Content` |

A collection name must contain 3 to 80 characters and cannot be blank. Each collection holds at most 50 distinct quote IDs. The quote must exist when it is added. Removing a quote that is not in the collection is a domain error; the DELETE endpoint checks first, so that case returns `404`. The collection controls additions and removals, and each item stores the quote ID and the UTC time it was added.

The creation response includes a `Location` header that points to the collection's GET route. A missing collection, quote, or item returns `404` where required.

Domain rule violations, including adding a quote already present in the collection, return `400` with `application/problem+json`. Concurrent writes return `409` with `application/problem+json` when a request saves against an older collection version or two requests try to insert the same quote at once.

## Authentication

> **Day 3: Microsoft Entra ID.** `POST` and `DELETE /api/quotes` also accept Entra ID v2 access tokens with the `Quotes.Write` permission, next to the internal JWT described below. Design, Azure Portal setup, configuration and verification: [Day3/piece1/README.md](../Day3/piece1/README.md).

> **Day 3 piece 2: authorization policies.** `POST` and `DELETE /api/quotes` require the `can-edit-quotes` policy (claim `permission: quotes.edit`; internal tokens issued before this change get 403 until refreshed), and `DELETE` also requires `can-delete-own-quote`: only the identity that created a quote may delete it (others get 403; quotes created before ownership existed cannot be deleted). Details: [Day3/piece2/README.md](../Day3/piece2/README.md).

> **Day 3 piece 3: API locked down end-to-end.** Every collection mutation now requires an access token and the `can-edit-quotes` policy; adding and removing items also requires `can-modify-own-collection` (only the identity that created the collection). The owner comes from the token: `ownerId` was removed from the request and the response, and existing collections lost their untrusted owner (they stay readable but cannot be modified). Login, refresh and logout stay anonymous. CI runs every test on GitHub Actions. Details: [Day3/piece3/README.md](../Day3/piece3/README.md).

| Request | JSON body | Success |
| --- | --- | --- |
| `POST /api/auth/login` | `{"email":"you@example.com","password":"..."}` | `200 OK` with `{"access_token":"...","refresh_token":"...","expires_in":900}` |
| `POST /api/auth/refresh` | `{"refresh_token":"..."}` | `200 OK` with a new `access_token`, `refresh_token` and `expires_in` |
| `POST /api/auth/logout` | `{"refresh_token":"..."}` | `204 No Content` |

All three endpoints are public: login uses the password; refresh and logout use the refresh token itself.

- **Wrong password or unknown email:** both return the same `401` problem response, `"Invalid email or password."`. When the email does not exist, the endpoint still checks the password against a dummy BCrypt hash with the same work factor, so both cases take about the same time.
- **Missing email or password:** returns `400`.
- **Password longer than 72 UTF-8 bytes:** returns `400`. BCrypt ignores everything after 72 bytes, so longer passwords are rejected instead of being silently truncated.

### Users and passwords

The `Users` table has `Id`, `Email` and `PasswordHash`.

- **Email:** trimmed and lowercased before it is saved or looked up. A unique index on `Email` therefore rejects the same address in a different case.
- **Password:** only the hash is stored, made with BCrypt.Net-Next at work factor 12 (`Services/PasswordHasher.cs`).
- **Migration:** the `AddUsers` migration only creates this table and its index. It does not touch quotes or collections, and `UserMigrationTests` checks that existing rows are unchanged.

### Access tokens

`Services/TokenService.cs` creates the token with `JsonWebTokenHandler` (Microsoft.IdentityModel.JsonWebTokens). The token is:

- signed with **HS256**;
- carries the claims `sub` (the user id), `email`, `jti`, `iss`, `aud`, `iat`, `nbf` and `exp`;
- valid for **15 minutes** (`Jwt:AccessTokenMinutes`).

`Extensions/AuthenticationExtensions.cs` registers `AddAuthentication().AddJwtBearer()` and `AddAuthorization()`. Every request with a token is checked for:

- **Signature:** must match the configured key.
- **Algorithm:** only HS256 (`ValidAlgorithms`). Unsigned (`alg: none`) and HS512 tokens are rejected.
- **Issuer and audience:** both must match the configuration.
- **Lifetime:** `exp` is required; `nbf` must have passed; `nbf` must not be later than `exp`; the token must not be expired. `ClockSkew` is zero, because the same process issues and validates tokens with one clock.

A rejected token returns `401` with `WWW-Authenticate: Bearer error="invalid_token", error_description="..."`. For example, an expired token gives `error_description="The token expired at '...'"`. A request without a token gets `WWW-Authenticate: Bearer`.

**Why there is a custom lifetime check.** The built-in check always reads the real system clock. `TokenValidationParameters.TimeProvider` exists in IdentityModel 8.19.2, but it is `internal`. Setting `JwtBearerOptions.TimeProvider` was tested: tokens issued with the test clock were still rejected as expired by the real clock.

`Services/JwtLifetimeValidator.cs` therefore repeats the built-in rules, using `IClock` for the time. It throws the same exception types as the built-in check, so the `WWW-Authenticate` messages do not change. Token creation and validation now share one clock, and tests expire a token by moving the clock forward instead of waiting 15 minutes.

Middleware order in `Program.cs`: `ExceptionMiddleware`, then `UseAuthentication`, then `UseAuthorization`, then the endpoints.

### Refresh tokens

A refresh token is 32 cryptographically random bytes, Base64Url-encoded. It is not a JWT, so it can never be used as an access token; a test checks this.

**Storage.** Only the SHA-256 hash (64 uppercase hex characters) is stored, in the `RefreshTokens` table. The `Token` and `ReplacedByToken` columns hold hashes, never raw tokens. A fast hash is enough: unlike a password, the token has 256 random bits and cannot be guessed. A leaked database therefore contains no usable token.

| Column | Meaning |
| --- | --- |
| `Id` | Primary key |
| `Token` | SHA-256 hash of the token. Unique index |
| `UserId` | Owner. Foreign key to `Users`, cascade delete |
| `FamilyId` | Shared by every token rotated from one login. Indexed |
| `ExpiresAt` | Issue time + `Jwt:RefreshTokenDays` (7) |
| `RevokedAt` | When it was rotated, logged out, or revoked by reuse detection |
| `ReplacedByToken` | Hash of the token that replaced it. Set only by rotation |

**Why `FamilyId`.** Each login starts a new family, so each device or session has its own chain. When reuse is detected the whole chain must be revoked, because the server cannot tell whether the attacker or the real client holds the stale copy. `FamilyId` makes that one indexed query and leaves the user's other sessions alone. Revoking by `UserId` would log out every device; following `ReplacedByToken` links one by one would be slow.

**Refresh (`POST /api/auth/refresh`).** In one write transaction:

1. Unknown token: `401`.
2. Token was already replaced: **reuse detected**. Every unrevoked token in its family is revoked, a security warning is logged, and the response is `401`. This is checked *before* expiry, so an old, expired token that was replaced still revokes its active descendants. Tokens that were already revoked keep their `RevokedAt` and `ReplacedByToken`.
3. Expired, or revoked by logout or an earlier reuse detection: `401`.
4. Otherwise the token is **rotated**: `RevokedAt` is set, `ReplacedByToken` gets the new token's hash, and the new token is inserted in the same family. The response contains a new access token and the new refresh token.

Every `401` has the same body, `"Invalid refresh token."`, so a caller cannot tell the cases apart. A missing or blank `refresh_token` returns `400`.

**Sliding expiry.** Every replacement gets a full new 7 days from the moment it is issued. A client that refreshes at least once a week stays logged in indefinitely; one that is idle for 7 days must log in again. There is no absolute maximum session length.

**Logout (`POST /api/auth/logout`).** Revokes the supplied token if it is still active. Only the newest token of a family is active, so this ends that session. The response is always `204`, also for unknown or already revoked tokens, so logout can be repeated and reveals nothing.

**Access tokens already issued stay valid until they expire.** Logout and reuse detection stop *new* access tokens from being issued. Access tokens already issued are stateless JWTs that are never checked against the database, so they keep working for up to 15 minutes. A test checks this.

**Reuse logging.** Reuse detection logs a warning (event `RefreshTokenReuseDetected`) with the user id, the family id and the number of tokens revoked. It never logs a token, a token hash, a password or the signing key; a test checks this.

**Concurrency.** Rotation, logout and family revocation each run in one transaction that commits all of its changes or none of them.

- `Database.BeginTransactionAsync()` on Microsoft.Data.Sqlite issues `BEGIN IMMEDIATE`, which takes SQLite's single write lock *before* the token is read. A second request with the same token waits (busy timeout, 30 seconds by default) until the first commits, then reads the updated row. A test proves that another connection cannot start writing while the transaction is open, even before anything has been read.
- So when two requests send the same token at the same time, one rotates it and the other then finds an already replaced token. That is reuse: it revokes the family, including the token the first request just issued. Result: one `200`, one `401`, no active token left in that family, and never two replacements. This is deliberately strict: a client that sends the same refresh twice is logged out and must log in again.
- Second line of defence: `RevokedAt` is an EF Core concurrency token, so the update is `... WHERE Id = @id AND RevokedAt IS NULL`. If that ever matched no row, EF throws `DbUpdateConcurrencyException`. The service rolls back, forgets its tracked entities and reads the token again from the database. If it was replaced in the meantime, reuse detection runs and revokes the family. Tests simulate this conflict.

### Configuration and secrets

`appsettings.json` contains only non-secret settings:

```json
"Jwt": { "Issuer": "QuotesApi", "Audience": "QuotesApi.Clients", "AccessTokenMinutes": 15 }
```

`Jwt:SigningKey` is a Base64-encoded random key. It is **not** in any committed file. The app refuses to start if the key is missing, is not valid Base64, or decodes to fewer than 32 bytes (256 bits).

For local development, store it with User Secrets. They live in `%APPDATA%\Microsoft\UserSecrets\<UserSecretsId>\secrets.json`, outside the repository, and are loaded only in the `Development` environment. Run these commands from the directory that contains `QuotesApi.csproj`. Windows PowerShell 5.1 is assumed; the commands avoid putting the key or password in your command history.

```powershell
# 1. A 256-bit random signing key
$bytes = New-Object byte[] 32
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
dotnet user-secrets set "Jwt:SigningKey" ([Convert]::ToBase64String($bytes))

# 2. A development user, created at startup in Development if it does not exist yet
dotnet user-secrets set "SeedUser:Email" "you@example.com"
$secure = Read-Host "Development user password (72 bytes max)" -AsSecureString
dotnet user-secrets set "SeedUser:Password" ([System.Net.NetworkCredential]::new('', $secure).Password)

dotnet user-secrets list   # check the keys exist; this prints the values, so do not share the output
```

The seed runs only in `Development`. It hashes the password with BCrypt (work factor 12) and logs only the new user's id. Changing `SeedUser:Password` later does not change an existing user.

Outside development, set the environment variable `Jwt__SigningKey` (two underscores) from a secret store.

The tests use the `Testing` environment, so they never read your User Secrets. Each test factory creates its own random key and random test-user password at runtime.

## Cancellation

Every endpoint takes a `CancellationToken`. ASP.NET Core binds it to `HttpContext.RequestAborted`, which is cancelled when the client disconnects. The token is passed through every layer.

```
HTTP request (RequestAborted)
  → endpoint lambda (CancellationToken ct)
  → ICollectionService / CollectionService (..., ct)   (Collection routes; see Day2/piece2)
  → IQuoteRepository / ICollectionRepository (..., ct)
  → EF Core ToListAsync / FirstOrDefaultAsync / SingleOrDefaultAsync / SaveChangesAsync(ct)
```

Repository methods require the token. They have no `= default` value, so a caller cannot leave it out by accident.

When the client cancels a request, `ExceptionMiddleware` logs it at `Information` level. If the response has not started, it sets status `499 Client Closed Request` and writes no body, because the client is gone. An `OperationCanceledException` that the client did not cause, such as an internal timeout, still returns `500` with `application/problem+json`.

The startup migration receives `ApplicationStopping`. The host connects Ctrl+C and SIGTERM to that token only once `app.Run()` starts, so the token is not signalled while migrations run. Pressing Ctrl+C during startup ends the process the default way.

### Database commit behaviour

`SaveChangesAsync` uses a transaction for its database changes. If cancellation is observed before the transaction commits, EF Core rolls the transaction back. A command that has already completed or a transaction that has already committed cannot be undone by cancellation; this matters with SQLite because an in-progress native command may continue. If the client disconnects after the commit, the change is saved but the client never receives the response. A client that retries should check the current state first. Adding a duplicate quote, for example, returns `400`.

### SQLite limitations

Microsoft.Data.Sqlite does not do truly asynchronous I/O. Its async methods run synchronously. EF Core and the provider check the token before each database operation starts, but an SQLite command that is already running is not reliably interrupted. With SQLite, cancellation stops the *next* database step. A server database such as SQL Server or PostgreSQL can also cancel a query while it runs.

### Database providers

`Database:Provider` selects the database. It is absent from `appsettings.json`, so the API uses SQLite and `ConnectionStrings:DefaultConnection` (`Data Source=quotes.db`) as before.

| `Database:Provider` | Context and migrations | Connection string |
| --- | --- | --- |
| absent or `Sqlite` | `QuoteDbContext`, `Migrations/` (the existing SQLite history) | optional; defaults to `Data Source=quotes.db` |
| `SqlServer` | `SqlServerQuoteDbContext`, `Migrations/SqlServer/` (one initial migration of the current model) | required, and must name a database explicitly (`Database` or `Initial Catalog`) that is not `master`, `model`, `msdb` or `tempdb`; startup stops otherwise |

Any other value stops startup with `Database:Provider must be 'Sqlite' or 'SqlServer'.` The values are case-insensitive. A SQL Server connection string that cannot be parsed stops startup with `ConnectionStrings:DefaultConnection is not a valid SQL Server connection string.`; the message never repeats the string, which may contain a password. A valid string is passed to EF Core unchanged, with all its options. The application code always asks for `QuoteDbContext`; with SQL Server it receives `SqlServerQuoteDbContext`, which has the same model. The second context type exists only because EF Core binds migrations to a context type, so the two migration sets never mix. Set the provider and its connection string together, through environment variables (`Database__Provider`, `ConnectionStrings__DefaultConnection`) or User Secrets, never in a committed file. Automatic retries (`EnableRetryOnFailure`) are deliberately off: the retrying execution strategy rejects the explicit transactions that refresh-token rotation uses. See [Day3/piece7/README.md](../Day3/piece7/README.md).

### Adding a migration

Every model change needs a migration for **both** providers. Run from this directory; `--context` is required because the project has two contexts, and each command names its provider after `--`:

```powershell
dotnet ef migrations add <Name> --context QuoteDbContext -- --Database:Provider=Sqlite
dotnet ef migrations add <Name> --context SqlServerQuoteDbContext --output-dir Migrations/SqlServer --namespace QuotesApi.Migrations.SqlServer `
  -- --Database:Provider=SqlServer "--ConnectionStrings:DefaultConnection=Server=design-time-only;Database=QuotesApiDesignTime"
```

The arguments after `--` reach the application's configuration and win over environment variables and User Secrets. That is why the SQLite command names its provider too: with `Database__Provider=SqlServer` set on the machine and no argument, `--context QuoteDbContext` resolves the SQL Server context (checked with `dotnet ef dbcontext info`). `migrations add` does not connect, so the placeholder server and database names are never used and no credentials are needed. Quote the connection-string argument in PowerShell, because `;` separates statements. Move the generated `SqlServerQuoteDbContextModelSnapshot.cs` into `Migrations/SqlServer/` if the tools place it elsewhere. There is deliberately no `IDesignTimeDbContextFactory`: the interface is covariant, so a factory for `SqlServerQuoteDbContext` would also be used for `--context QuoteDbContext` and put SQLite migrations into the SQL Server set. `DatabaseProviderRegistrationTests` (no Docker needed) fails when either provider has pending model changes, and `Quotes.Tests.SqlServer` checks the SQL Server migrations against a real server.

## Run locally with a temporary database

In PowerShell, run these commands from the directory that contains `QuotesApi.csproj`.

```powershell
dotnet build
$db = Join-Path ([System.IO.Path]::GetTempPath()) "quotes-manual-$([guid]::NewGuid()).db"
$env:ConnectionStrings__DefaultConnection = "Data Source=$db"
$env:ASPNETCORE_ENVIRONMENT = "Development"   # loads User Secrets and seeds the development user
dotnet run --no-build --no-launch-profile -- --urls http://127.0.0.1:5080
```

Set up the User Secrets first (see [Configuration and secrets](#configuration-and-secrets)), or startup stops with `Jwt:SigningKey is missing`.

The app applies pending migrations at startup. `AddCollections` creates the `Collections` and `CollectionItems` tables and preserves existing quotes. `AddQuoteSoftDelete` adds `Quotes.IsDeleted` and sets it to `false` for existing quotes. `AddUsers` creates the `Users` table and leaves existing data unchanged. `AddRefreshTokens` creates the `RefreshTokens` table and its indexes and leaves existing data unchanged. To apply migrations explicitly, run `dotnet ef database update --connection "$env:ConnectionStrings__DefaultConnection"` after setting the temporary connection string and before starting the server.

## Try it with curl.exe

Run these commands in a second PowerShell terminal once the server is listening.

```powershell
$base = 'http://127.0.0.1:5080'
$json = @('-H', 'Content-Type: application/json', '--data-binary', '@-')

# Log in as the development user. The password is typed, not saved in history.
$secure = Read-Host "Password" -AsSecureString
$login = @{ email = 'you@example.com'; password = [System.Net.NetworkCredential]::new('', $secure).Password } |
    ConvertTo-Json -Compress | curl.exe -fsS @json "$base/api/auth/login" | ConvertFrom-Json
$auth = @('-H', "Authorization: Bearer $($login.access_token)")

# Exchange the refresh token for a new pair. The old refresh token is now revoked.
$refreshed = @{ refresh_token = $login.refresh_token } | ConvertTo-Json -Compress |
    curl.exe -fsS @json "$base/api/auth/refresh" | ConvertFrom-Json
$auth = @('-H', "Authorization: Bearer $($refreshed.access_token)")
# Log out of this session: 204. The access token in $auth still works until it expires.
@{ refresh_token = $refreshed.refresh_token } | ConvertTo-Json -Compress | curl.exe -sSi @json "$base/api/auth/logout"
# Sending the first refresh token again is reuse: 401, and a warning is logged.
@{ refresh_token = $login.refresh_token } | ConvertTo-Json -Compress | curl.exe -sSi @json "$base/api/auth/refresh"

$quoteId = ('{"author":"Thinkschool","text":"Small steps count."}' |
    curl.exe -fsS @json @auth "$base/api/quotes" | ConvertFrom-Json).id
$collectionId = ('{"name":"Motivational Quotes"}' |
    curl.exe -fsS @json @auth "$base/api/collections" | ConvertFrom-Json).id

$item = @{ quoteId = $quoteId } | ConvertTo-Json -Compress
$itemsUrl = "$base/api/collections/$collectionId/items"
$item | curl.exe -sSi @json @auth $itemsUrl         # 200
curl.exe -sSi "$base/api/collections/$collectionId" # 200, includes the item (GET is public)
$item | curl.exe -sSi @json @auth $itemsUrl         # 400, with headers and body
curl.exe -sSi -X DELETE @auth "$itemsUrl/$quoteId"   # 204 (owner only since Day 3 piece 3)
curl.exe -sSi "$base/api/quotes/$quoteId"            # 200
```

The manual verification below was recorded before authentication was added. It used quote ID `2` and collection ID `1`. The duplicate request returned HTTP `400 Bad Request` with content type `application/problem+json` and this response body.

```json
{"title":"Collection rule violated","status":400,"detail":"This quote is already in the collection.","instance":"/api/collections/1/items"}
```

## JWT demonstrations with curl.exe

Start the server as described in [Run locally](#run-locally-with-a-temporary-database), then run these commands in a second PowerShell terminal. Never paste a real token or password into this README or a commit. Redact them in any recorded output.

```powershell
$base = 'http://127.0.0.1:5080'
$json = @('-H', 'Content-Type: application/json', '--data-binary', '@-')
$secure = Read-Host "Password" -AsSecureString
function Get-AccessToken {
    (@{ email = 'you@example.com'; password = [System.Net.NetworkCredential]::new('', $secure).Password } |
        ConvertTo-Json -Compress | curl.exe -fsS @json "$base/api/auth/login" | ConvertFrom-Json).access_token
}
```

**1. Missing token.**

```powershell
'{"author":"Ada","text":"No token"}' | curl.exe -sSi @json "$base/api/quotes"
```

Recorded result:

```http
HTTP/1.1 401 Unauthorized
Content-Length: 0
Date: Tue, 08 Dec 2026 09:30:13 GMT
Server: Kestrel
WWW-Authenticate: Bearer
```

**2. Valid token.**

```powershell
$token = Get-AccessToken
'{"author":"Kavin V","text":"Never stop learning"}' | curl.exe -sSi @json -H "Authorization: Bearer $token" "$base/api/quotes"
```

The login response returned `expires_in: 900`. The recorded result was:

```http
HTTP/1.1 201 Created
Content-Type: application/json; charset=utf-8
Date: Tue, 08 Dec 2026 09:31:16 GMT
Server: Kestrel
Location: /api/quotes/1
Transfer-Encoding: chunked

{"id":1,"author":"Kavin V","text":"Never stop learning"}
```

The assessment mentions `200`, but `201 Created` is the existing correct REST response for successful quote creation.

**3. Expired token.** The token lifetime comes from configuration. For this demonstration only, restart the server with a one-minute lifetime in the first terminal. It is still a real token from the real server; only the setting is shorter.

```powershell
# First terminal: stop the server (Ctrl+C), then
$env:Jwt__AccessTokenMinutes = '1'
dotnet run --no-build --no-launch-profile -- --urls http://127.0.0.1:5080
```

```powershell
# Second terminal
$token = Get-AccessToken
Start-Sleep -Seconds 65
'{"author":"Ada","text":"Expired token"}' | curl.exe -sSi @json -H "Authorization: Bearer $token" "$base/api/quotes"
```

Recorded result:

```http
HTTP/1.1 401 Unauthorized
Content-Length: 0
Date: Tue, 08 Dec 2026 09:40:02 GMT
Server: Kestrel
WWW-Authenticate: Bearer error="invalid_token", error_description="The token expired at '12/08/2026 09:38:17'"
```

For this run, the token lifetime was temporarily set to 60 seconds and the request was sent after it expired. The environment variable was removed afterward. To restore the default after repeating the demonstration, run `Remove-Item Env:Jwt__AccessTokenMinutes` in the first terminal and restart the server.

## Tests

`QuotesApi.slnx` in the repository root contains the API and four test projects. Three run anywhere; `Quotes.Tests.SqlServer` needs Docker (see below).
The Release suite has 147 passing tests: the 119 tests from the JWT step and 28 refresh-token tests (20 integration tests in `RefreshTokenApiTests`, 1 migration test in `RefreshTokenMigrationTests` and 7 domain tests in `Tests.Domain/RefreshTokenTests`).
Day 3 added the Entra ID and configuration-isolation tests (`EntraAuthTests`, `UnvalidatedJwtReaderTests`, `ConfigurationIsolationTests`); see [Day3/piece1/README.md](../Day3/piece1/README.md#tests) for the current counts.

| Project | What it tests | Uses |
| --- | --- | --- |
| `Quotes.Tests.Unit` | `Quote.Create` and `Quote` invariants (moved here from `Tests.Domain` on Day 3), `JwtLifetimeValidator`, `PasswordHasher` input limits, `TokenService` and `RefreshTokenService` decisions, with a substituted `IClock` and repository; no database, HTTP or file system. Since Day 3 piece 6 also the in-memory `OwnerResolver`/authorization-handler, `Collection` and `UnvalidatedJwtReader` tests moved from the integration project. See [Day3/piece5/README.md](../Day3/piece5/README.md) and [Day3/piece6/README.md](../Day3/piece6/README.md) | xUnit v3, Fluent Assertions 7.2.2, NSubstitute 6.2.0 |
| `Tests.Domain` | `Collection`, `Result<T>`, `User` and `RefreshToken` rules, and `PasswordHasher`, in memory | xUnit v3, Fluent Assertions 7.2.2 |
| `Quotes.Tests.Integration` (named `QuotesApi.Tests` before Day 3 piece 6) | API responses, soft deletion, the `AddQuoteSoftDelete`, `AddUsers` and `AddRefreshTokens` migrations on existing data, concurrent updates, dependency lifetimes, JWT login and validation, refresh-token rotation, logout, reuse detection and concurrent refresh, migrations applied at startup, host isolation, and the `Database:Provider` registration (Day 3 piece 7). See [Day3/piece6/README.md](../Day3/piece6/README.md) | xUnit v3, `WebApplicationFactory<Program>`, Fluent Assertions 7.2.2 (new tests), controllable clock, isolated SQLite database per test: a named shared-cache in-memory database by default, a temporary file only for the locking/concurrency and file-cleanup tests marked `[FileDatabase]` |
| `Quotes.Tests.SqlServer` (Day 3 piece 7) | The API on a real SQL Server 2022: the SQL Server migrations, quote persistence, validation, 401/403, concurrent collection changes, refresh-token rotation, reuse detection, concurrent refresh, `datetimeoffset` precision and transaction rollback, with the database state checked after each request. See [Day3/piece7/README.md](../Day3/piece7/README.md) | xUnit v3, Testcontainers.MsSql 4.17.0 (one container per run, one new database per test), `WebApplicationFactory<Program>`, Fluent Assertions 7.2.2; **needs Docker** |

How the integration tests authenticate:

- Tests that create or delete quotes log in through the real `POST /api/auth/login` before each test, and send the returned token on every request. The real JwtBearer handler and `RequireAuthorization()` check each request; there is no test-only bypass in the application.
- The test user is inserted with a BCrypt work factor of 4 to keep the tests fast. BCrypt stores the work factor inside the hash, so the login code is the same as in production.
- Login happens before any test arms the cancellation interceptor or the concurrent-save gate, so it does not affect those tests.
- Each migration test migrates to an exact migration name, so a later migration does not change what an older test checks.
- `QuotesApiFactory` pins `Database:Provider=Sqlite` and its own connection string with `UseSetting`, because the provider is read while services are registered, before the factory removes environment variables and User Secrets. A developer's `Database__Provider=SqlServer` therefore cannot redirect the SQLite tests (`SqliteProviderIsolationTests`).
- Each test gets its own `QuotesApiFactory` and its own database. By default it is `Data Source=quotes-<guid>;Mode=Memory;Cache=Shared;Pooling=False`: the name is unique per factory, every `DbContext` opens its own connection, and a keep-alive connection opened before startup keeps the database alive until the factory is disposed (SQLite deletes a named in-memory database when its last connection closes). Tests that check SQLite's file write lock or concurrent writers use `[FileDatabase("reason")]` and a temporary file, because shared-cache in-memory databases lock per table (`SQLITE_LOCKED`) rather than per database file (`SQLITE_BUSY`) as production does. The migration upgrade tests use their own `DbContext` and temporary file, not the factory.

Build everything (including `Quotes.Tests.SqlServer`, which compiles without Docker) and run the three Docker-free projects from the repository root. These are the commands CI's `build-and-test` job runs:

```powershell
dotnet build .\QuotesApi.slnx -c Release
dotnet test .\QuotesApi\Quotes.Tests.Unit\Quotes.Tests.Unit.csproj -c Release --no-build
dotnet test .\QuotesApi\Tests.Domain\Tests.Domain.csproj -c Release --no-build
dotnet test .\QuotesApi\Quotes.Tests.Integration\Quotes.Tests.Integration.csproj -c Release --no-build
```

Run the SQL Server tests only on a machine with Docker (CI's `sqlserver-integration` job does this). Without Docker every one of them fails with `DockerUnavailableException`; none is skipped. `dotnet test .\QuotesApi.slnx` would include them, so use the project commands above on a machine without Docker.

```powershell
dotnet test .\QuotesApi\Quotes.Tests.SqlServer\Quotes.Tests.SqlServer.csproj -c Release --no-build
```

Run only the domain tests from this directory:

```powershell
dotnet build .\Tests.Domain\Tests.Domain.csproj -c Release
dotnet test .\Tests.Domain\Tests.Domain.csproj -c Release --no-build --no-restore -p:TestingPlatformDotnetTestSupport=true
```

The domain tests use no database, HTTP client, mocks, fixtures, or setup methods. Each test builds its own `Collection`; collection tests use the fixed timestamp `DateTimeOffset.UnixEpoch`. To see per-test timings, run the test executable directly with `.\Tests.Domain\bin\Release\net10.0\Tests.Domain.exe -xml result.xml`.

Run only the API and integration tests from this directory:

```powershell
dotnet build .\Quotes.Tests.Integration\Quotes.Tests.Integration.csproj -c Release
dotnet test .\Quotes.Tests.Integration\Quotes.Tests.Integration.csproj -c Release --no-build --no-restore -p:TestingPlatformDotnetTestSupport=true
```

`QuotesApi.csproj` lists all four test folders in `DefaultItemExcludes`. Without that, the API project would compile the test files. A new test project inside this directory must be added there too.

## Known limitations

- ~~`ownerId` comes from the request body. Collections are not linked to the logged-in user, and the collection endpoints are public.~~ Fixed in Day 3 piece 3: the owner comes from the validated token and only the owner can change a collection ([Day3/piece3/README.md](../Day3/piece3/README.md)).

### Authentication limitations

- **Access tokens survive logout and reuse detection.** Revoking refresh tokens does not revoke access tokens already issued; they work until they expire (at most 15 minutes). Stopping them sooner would need a deny-list checked on every request.
- **Strict concurrent refresh.** Two simultaneous refreshes with the same token count as reuse and end that session. There is no grace period for clients that retry.
- **Sliding refresh expiry, no absolute limit.** A session refreshed at least weekly never has to log in again.
- **Old refresh-token rows are never deleted.** Expired and revoked rows stay in `RefreshTokens`; production would need a periodic cleanup.
- **Logout does not run reuse detection.** Logging out with an already replaced token returns `204` and changes nothing; only `/refresh` detects reuse.
- **No "log out everywhere".** Logout ends one session (family). There is no endpoint to revoke all of a user's sessions.
- **SQLite serializes writers.** Every refresh holds the database's single write lock for a few milliseconds. This is correct but limits throughput; a server database would lock rows instead.
- **Access tokens cannot be revoked.** A stolen access token works until it expires (at most 15 minutes). Deleting a user does not invalidate tokens already issued.
- **No brute-force protection.** Login has no rate limiting or account lockout. ASP.NET Core's rate-limiting middleware could add this.
- **Timing is only roughly equal.** The dummy hash makes unknown-email and wrong-password logins take about the same time, but this is not a guarantee against every timing measurement.
- **One signing key.** The key has no `kid`, and there is no key rotation. Changing the key logs everyone out.
- **No user management.** There is no registration, password change or password reset. Users come only from the development seed.
- **Detailed error descriptions in Development only.** Since Day 3, `WWW-Authenticate` includes `error_description` only in the Development environment (setting `AuthenticationErrors:IncludeDetails`; see [Day3/piece1/README.md](../Day3/piece1/README.md#7-configuration)). Elsewhere a rejected token gets `error="invalid_token"` without a description.
- **Empty 401 body for token failures.** A 401 caused by a missing or invalid token has an empty body, which is JwtBearer's default. Only failed logins return a problem-details body.
- **HTTP in local runs.** Tokens and passwords must only travel over HTTPS outside local development.
- **User Secrets are not encrypted.** They are for development only.
- **Startup order.** Migrations run before options validation stops a misconfigured app, so a missing key still lets pending migrations (such as `AddRefreshTokens`) run first.
- **Custom lifetime check.** `JwtLifetimeValidator` repeats the library's lifetime rules so it can use `IClock`. If a future IdentityModel version makes `TimeProvider` public, the built-in validator could be used again.
- Deleting a quote can leave its ID in a collection. The item can still be removed using the collection endpoint.
- Soft-deleted quotes cannot be restored through the API.
- Existing quote rows are not re-validated. Rows saved before the length rules may exceed them.
- Simultaneous deletes of the same quote can both return `204` instead of one returning `409`.
- Adding a quote to a collection checks that the quote is active, but the check and the save are separate steps. If the quote is deleted between them, the item is still added. The result is the same as deleting the quote just after adding it, which is already allowed. This race existed with physical deletion too. Closing it would need a concurrency check spanning `Quote` and `Collection`, which is outside this exercise.
