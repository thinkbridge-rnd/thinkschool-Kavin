# Piece 5 - xUnit unit tests with Fluent Assertions

## 1. Assessment objective

Add a dedicated, fast unit test project, `Quotes.Tests.Unit`, that tests production classes in isolation with xUnit, Fluent Assertions and NSubstitute, covering four mandatory areas:

| Area | Production code under test |
| --- | --- |
| A. Validators | `JwtLifetimeValidator` (token lifetime rules), `PasswordHasher` input limits, and `Quote.Create`'s field validation |
| B. `Quote.Create` factory | `Quote.Create`, `Result<Quote>`, `Quote` invariants and ownership |
| C. Refresh-token reuse detection | `RefreshTokenService` (issue, rotate, reuse detection, family revocation, expired/revoked tokens, concurrency retry, logout) |
| D. `IClock`-dependent services | `JwtLifetimeValidator`, `TokenService`, `RefreshTokenService`, with a substituted `IClock` |

The repository has **no separate validator classes**: validation lives in `Quote.Create` (returns `Result<Quote>` with `DomainError`s), `JwtLifetimeValidator` (throws IdentityModel exceptions), `PasswordHasher` (72 UTF-8 byte limit) and the login/refresh endpoints. The endpoint checks are inline lambdas that can only be exercised over HTTP, so they stay covered by the integration tests; no validator was invented for this piece.

Branch: `day3-unit-testing`, created from `main` at `a7e7458` (after PR #10).

## 2. Unit test project structure

```
QuotesApi.slnx
└── QuotesApi/
    ├── QuotesApi.csproj                 (API; DefaultItemExcludes now also lists Quotes.Tests.Unit/**)
    ├── Quotes.Tests.Unit/               NEW: unit tests, no I/O
    │   ├── Quotes.Tests.Unit.csproj
    │   ├── Models/
    │   │   └── QuoteTests.cs            Quote.Create + Quote           (31 tests; moved from Tests.Domain + 3 new)
    │   └── Services/
    │       ├── JwtLifetimeValidatorTests.cs   JwtLifetimeValidator    (18 tests)
    │       ├── PasswordHasherTests.cs         PasswordHasher          (15 tests)
    │       ├── RefreshTokenServiceTests.cs    RefreshTokenService     (16 tests)
    │       └── TokenServiceTests.cs           TokenService            (11 tests)
    ├── Tests.Domain/                    existing in-memory domain tests (Collection, Result, User, RefreshToken, PasswordHasher)
    └── QuotesApi.Tests/                 existing integration tests (WebApplicationFactory + SQLite)
```

The folder layout mirrors the production namespaces (`Models`, `Services`); there is **one test class per production class**. Test counts are per test case, as the runner counts them (each `InlineData` row is one test).

**Reused and moved tests.** `Tests.Domain/QuoteTests.cs` already covered `Quote.Create` well (28 test cases). Keeping it and writing a second `QuoteTests` class would have duplicated it, so it was **moved** (`git mv`) into `Quotes.Tests.Unit/Models/QuoteTests.cs`. Every original assertion is unchanged; the tests were given explicit Arrange/Act/Assert sections, and the names that did not follow `Method_StateUnderTest_ExpectedBehavior` were renamed:

| Before (Tests.Domain) | After (Quotes.Tests.Unit) |
| --- | --- |
| `Create_RecordsTheOwner` | `Create_ValidOwner_RecordsTheOwner` |
| `IsOwnedBy_AnotherKey_IsFalse` | `IsOwnedBy_AnotherKey_ReturnsFalse` |
| `Create_WithoutOwner_Throws` | `Create_MissingOwner_ThrowsArgumentException` |
| `Create_WithOwnerLongerThanTheLimit_Throws` | `Create_OwnerLongerThanLimit_ThrowsArgumentException` |
| `Create_TrimsAuthorAndText` | `Create_PaddedAuthorAndText_TrimsBoth` |
| `Create_LengthIsCheckedAfterTrimming` | `Create_MaximumLengthAfterTrimming_Succeeds` |
| `Create_Failure_HasNoValue` | `Value_FailedResult_ThrowsInvalidOperationException` |
| `Text_HasOnlyAPrivateInitAccessor` | `Text_Setter_IsPrivateInitOnly` |
| `Quote_HasNoPublicConstructor` | `Constructors_PublicAccess_AreNotAvailable` |
| `Delete_MarksQuoteAsDeletedAndKeepsItsValues` | `Delete_ActiveQuote_MarksDeletedAndKeepsValues` |
| `Delete_CalledTwice_StaysDeleted` | `Delete_AlreadyDeletedQuote_StaysDeleted` |

The other eight names already followed the convention and were kept. Three cases were added: `Create_OwnerAtMaximumLength_Succeeds`, `Create_InvalidOwnerAndInvalidFields_ThrowsBeforeValidatingFields`, `Create_AuthorTooLongAndTextMissing_ReturnsBothErrorsInFieldOrder`.

Everything else in `Tests.Domain` (`RefreshToken` entity, `User`, `Collection`, `Result<T>`, BCrypt hashing) stays where it is and is **not** duplicated: the new `RefreshTokenServiceTests` test the service's decisions, not the entity; `PasswordHasherTests` test the input limits, not the (slow) BCrypt hashing already covered by `UserTests`.

## 3. Packages and their purposes

| Package | Version | Purpose | Licence |
| --- | --- | --- | --- |
| `xunit.v3` | 3.2.2 | Test framework (`[Fact]`, `[Theory]`, `[InlineData]`) | Apache-2.0 |
| `xunit.runner.visualstudio` | 4.0.1 | Lets `dotnet test` and IDEs discover and run the tests | Apache-2.0 |
| `Microsoft.NET.Test.Sdk` | 18.0.1 | Test host used by `dotnet test` | MIT |
| `FluentAssertions` | 7.2.2 | Readable result assertions (`result.Errors.Should().Equal(...)`) | Apache-2.0 |
| `NSubstitute` | 6.2.0 (latest on NuGet; .nuspec licence `BSD-3-Clause`) | Substitutes for `IClock`, `IRefreshTokenRepository`, `IDbContextTransaction`, `ILogger<T>`, and interaction checks (`Received`, `DidNotReceive`) | BSD-3-Clause |

The xUnit, Test SDK and Fluent Assertions versions match the existing test projects. Fluent Assertions stays on **7.x** on purpose: version 8 is released under a commercial licence. No mocking library existed in the repository before, so NSubstitute was added as requested. The project references `QuotesApi.csproj` only; it has no reference to `Microsoft.AspNetCore.Mvc.Testing` and cannot start a test server.

## 4. The AAA pattern

Every test has three explicit sections, each marked with a comment:

- **Arrange**: create the inputs, the substitutes and the object under test, all inside the test itself. There are no constructors, setup methods or fixtures, so a test can be read top to bottom without looking elsewhere. Small static helpers (for example `FixedClock(now)`, `UserWithId(7)`) are called explicitly from Arrange.
- **Act**: perform exactly one behaviour (one call, or for an exception test, build the delegate `var act = () => ...`).
- **Assert**: check the result with Fluent Assertions and the interactions with NSubstitute.

An automated check over the test sources confirmed that all 56 test methods have the three comments in this order and follow the naming convention.

## 5. Naming convention

`Method_StateUnderTest_ExpectedBehavior`, for example:

- `Create_AuthorWith201Characters_ReturnsAuthorLengthError`
- `Validate_NoExpiry_ThrowsNoExpirationWithoutReadingTheClock`
- `RotateAsync_AlreadyRotatedToken_RevokesTheWholeFamilyAndReturnsNull`

## 6. Test coverage matrix

| Category | Requirement | Tests |
| --- | --- | --- |
| A. Validators | Valid input | `JwtLifetimeValidatorTests.Validate_TokenWithinItsLifetime_ReturnsTrue`, `QuoteTests.Create_ValidInput_ReturnsActiveQuote` |
| | Null, empty, whitespace | `QuoteTests.Create_MissingAuthor_ReturnsAuthorRequiredError` and `…MissingText…` (null, "", whitespace), `QuoteTests.Create_MissingOwner_ThrowsArgumentException`, `PasswordHasherTests.Hash_MissingPassword_ThrowsArgumentException`, `…Verify_MissingPassword_ThrowsArgumentException`, `JwtLifetimeValidatorTests.Validate_NoExpiry_ThrowsNoExpirationWithoutReadingTheClock` |
| | Boundaries | `PasswordHasherTests.IsWithinLengthLimit_PasswordOfGivenUtf8Size_ReturnsExpected` (72/73 bytes with 1-, 2-, 3- and 4-byte characters), `JwtLifetimeValidatorTests.Validate_ExpiryRelativeToNow_IsExclusiveAndHonoursClockSkew`, `…Validate_NotBeforeRelativeToNow_HonoursClockSkew`, `QuoteTests` 1/200/201 and 1/1000/1001 characters, owner 100/101 |
| | Invalid values | `JwtLifetimeValidatorTests.Validate_NotBeforeAfterExpiry_ThrowsInvalidLifetimeWithBothTimes`, `…Validate_NotBeforeEqualToExpiry_IsNotAStructuralErrorAndFollowsTheClockRules` (nbf == exp is allowed structurally, then follows the clock rules: 5 cases), `PasswordHasherTests.Hash_PasswordOver72Utf8Bytes_ThrowsBeforeHashing`, `…Verify_PasswordOver72Utf8Bytes_ThrowsInsteadOfComparingATruncatedPassword` |
| | Multiple failures | `QuoteTests.Create_BothFieldsInvalid_ReturnsBothErrors`, `QuoteTests.Create_AuthorTooLongAndTextMissing_ReturnsBothErrorsInFieldOrder` |
| B. `Quote.Create` | Success | `Create_ValidInput_ReturnsActiveQuote`, `Create_PaddedAuthorAndText_TrimsBoth`, `Create_OneCharacterAuthorAndText_Succeeds`, `Create_MaximumLengthAuthorAndText_Succeeds`, `Create_MaximumLengthAfterTrimming_Succeeds` |
| | Every failure mode | author missing / too long, text missing / too long, both, owner missing / too long (exception, checked first), `Value_FailedResult_ThrowsInvalidOperationException` |
| | Invariants | `Text_Setter_IsPrivateInitOnly`, `Constructors_PublicAccess_AreNotAvailable`, `Delete_ActiveQuote_MarksDeletedAndKeepsValues`, `Delete_AlreadyDeletedQuote_StaysDeleted` |
| | Ownership | `Create_ValidOwner_RecordsTheOwner`, `IsOwnedBy_AnotherKey_ReturnsFalse` (4 cases), `Create_OwnerAtMaximumLength_Succeeds` |
| C. Refresh tokens | Valid token, rotation | `RefreshTokenServiceTests.IssueAsync_User_AddsHashedTokenInANewFamilyExpiringAfterTheConfiguredLifetime`, `RotateAsync_ActiveToken_RevokesItAndAddsASuccessorInTheSameFamily` |
| | Reuse of a rotated token | `RotateAsync_AlreadyRotatedToken_RevokesTheWholeFamilyAndReturnsNull`, `RotateAsync_AlreadyRotatedToken_LogsASecurityEventWithoutTokensOrHashes` |
| | Family revocation | the two above, plus `RotateAsync_ExpiredButAlreadyRotatedToken_StillRevokesTheFamily`, `RotateAsync_ConcurrencyConflictThenTokenReplacedMeanwhile_DetectsReuseOnTheRetry` |
| | Expired or revoked tokens | `RotateAsync_TokenAtTheExpiryBoundary_RotatesOnlyBeforeExpiry` (2 cases), `RotateAsync_ExpiredToken_ReturnsNullWithoutRevokingTheFamily`, `RotateAsync_TokenRevokedByLogout_ReturnsNullWithoutRevokingTheFamily`, `RotateAsync_UnknownToken_ReturnsNullAndWritesNothing` |
| | Dependency interactions | every test above checks `Add`, `SaveChangesAsync`, `CommitAsync`, `GetFamilyAsync` with `Received`/`DidNotReceive`; `RotateAsync_ConcurrencyConflictThenTokenStillActive_RollsBackRereadsAndRotates` checks `RollbackAsync`, `DiscardChanges` and two transactions; `RotateAsync_ConcurrencyConflictOnTheRetryToo_PropagatesAfterRollingBackBothTransactions` checks that a second conflict propagates after both transactions are rolled back and disposed (one retry only); `RevokeAsync_ActiveToken_RevokesItAtTheCurrentTimeAndCommits`, `RevokeAsync_AlreadyRevokedToken_KeepsOriginalRevocationAndWritesNothing`, `RevokeAsync_UnknownToken_WritesNothing` |
| D. `IClock` | Substituted clock, deterministic | every clock-dependent test uses `Substitute.For<IClock>()` returning fixed instants |
| | Expiry boundaries | `JwtLifetimeValidatorTests.Validate_ExpiryRelativeToNow_IsExclusiveAndHonoursClockSkew`, `RefreshTokenServiceTests.RotateAsync_TokenAtTheExpiryBoundary_RotatesOnlyBeforeExpiry` |
| | Time moving | `JwtLifetimeValidatorTests.Validate_ClockMovesPastExpiry_RejectsATokenItAcceptedBefore`, `TokenServiceTests.CreateAccessToken_ClockAdvancedBetweenCalls_EachTokenUsesTheTimeItWasIssued` (clock returns successive values) |
| | Generated timestamps | `TokenServiceTests.CreateAccessToken_FixedClock_SetsIssuedAtNotBeforeAndExpiryFromTheClock`, `RefreshTokenServiceTests.IssueAsync_…` (`ExpiresAt`), `RotateAsync_ActiveToken_…` (`RevokedAt`, successor `ExpiresAt`), `RevokeAsync_ActiveToken_…` (`RevokedAt`) |
| | Clock not read when not needed | `JwtLifetimeValidatorTests.Validate_NoExpiry_…`, `…NotBeforeAfterExpiry_…` (`clock.DidNotReceive().UtcNow`) |

No test uses `Thread.Sleep`, `Task.Delay`, `DateTime.Now`/`UtcNow`, a database, an HTTP client, the file system, or `WebApplicationFactory` (checked by searching the test sources).

**Why `RefreshTokenService` needed no production change.** It depends on `IRefreshTokenRepository`, whose `BeginWriteTransactionAsync` returns EF Core's `IDbContextTransaction` **interface**; together with `IClock` and `ILogger<T>`, everything it touches can be substituted. The tests therefore exercise the real decision code (reuse check before expiry, family revocation, rollback and re-read on `DbUpdateConcurrencyException`) without mocking `DbSet` and without extracting a new component. Whether the transaction really holds SQLite's write lock, and what two truly concurrent requests do, is database behaviour and remains covered by the integration tests (`RefreshTokenApiTests.WriteTransaction_HoldsTheSqliteWriteLockBeforeTheTokenIsRead`, `…ConcurrentRefreshes_WithTheSameToken_…`).

**Mutation check.** To show the tests detect real regressions, production rules were broken one at a time (each file restored afterwards) and the unit project was run:

| Mutant | Failing unit tests |
| --- | --- |
| Reuse ignored once the replaced token expired | 4 |
| Family revocation does nothing | 4 |
| Refresh-token expiry made inclusive (`<` instead of `<=`) | 1 |
| Access-token expiry made inclusive | 3 |
| Clock skew ignored for `nbf` | 1 |
| Token times taken from `DateTime.UtcNow` instead of `IClock` | 2 |
| Password limit counted in characters instead of UTF-8 bytes | 4 |
| Author limit off by one | 2 |
| No fresh read (`DiscardChanges`) after a concurrency conflict | 2 |
| No rollback when a conflict occurs (added with the review corrections) | 2 |
| `nbf == exp` treated as a structural error (`>=` instead of `>`; added with the review corrections) | 5 |

## 7. Three sample tests

### Parameterized validator test (`JwtLifetimeValidatorTests`)

```csharp
[Theory]
[InlineData(0, 0L, false)]                     // exactly at expiry: rejected (exclusive)
[InlineData(0, 1L, true)]                      // one tick before expiry: accepted
[InlineData(120, -120L * TimeSpan.TicksPerSecond, false)] // expired exactly the skew ago
[InlineData(120, -119L * TimeSpan.TicksPerSecond, true)]  // expired, but within the skew
public void Validate_ExpiryRelativeToNow_IsExclusiveAndHonoursClockSkew(int skewSeconds, long expiresOffsetTicks, bool expectedValid)
{
    // Arrange
    var clock = Substitute.For<IClock>();
    clock.UtcNow.Returns(Now);
    var parameters = new TokenValidationParameters { ClockSkew = TimeSpan.FromSeconds(skewSeconds) };
    var expires = Now.UtcDateTime.AddTicks(expiresOffsetTicks);

    // Act
    var act = () => JwtLifetimeValidator.Validate(notBefore: null, expires, parameters, clock);

    // Assert
    if (expectedValid)
        act.Should().NotThrow();
    else
        act.Should().Throw<SecurityTokenExpiredException>().Which.Expires.Should().Be(expires);
}
```

### `Quote.Create` factory test (`QuoteTests`)

```csharp
[Fact]
public void Create_BothFieldsInvalid_ReturnsBothErrors()
{
    // Arrange
    const string author = " ";
    var text = new string('t', 1001);

    // Act
    var result = Quote.Create(author, text, Owner);

    // Assert
    result.IsSuccess.Should().BeFalse();
    result.Errors.Should().Equal(
        new DomainError("author", "Author is required."),
        new DomainError("text", "Text must be 1000 characters or fewer."));
}
```

### Refresh-token reuse detection with a substituted clock (`RefreshTokenServiceTests`)

```csharp
[Fact]
public async Task RotateAsync_AlreadyRotatedToken_RevokesTheWholeFamilyAndReturnsNull()
{
    // Arrange: t1 was rotated to t2 an hour ago; t1 is presented again
    var repository = Substitute.For<IRefreshTokenRepository>();
    var transaction = Substitute.For<IDbContextTransaction>();
    repository.BeginWriteTransactionAsync(Ct).Returns(transaction);
    var user = UserWithId(7);
    var rotatedAt = Now.AddHours(-1);
    var first = TokenFor(user, "raw-t1", expiresAt: Now.AddDays(6));
    var second = first.Rotate(TokenService.HashRefreshToken("raw-t2"), rotatedAt, Now.AddDays(7));
    repository.FindByTokenHashAsync(TokenService.HashRefreshToken("raw-t1"), Ct).Returns(first);
    repository.GetFamilyAsync(first.FamilyId, Ct).Returns([first, second]);
    var logger = Substitute.For<ILogger<RefreshTokenService>>();
    var service = CreateService(repository, FixedClock(Now), logger);

    // Act
    var rotation = await service.RotateAsync("raw-t1", Ct);

    // Assert
    rotation.Should().BeNull();
    second.RevokedAt.Should().Be(Now, "the still-active descendant is revoked");
    second.ReplacedByToken.Should().BeNull();
    first.RevokedAt.Should().Be(rotatedAt, "an already revoked token keeps its original timestamp");
    first.ReplacedByToken.Should().Be(TokenService.HashRefreshToken("raw-t2"), "the chain stays intact");
    repository.DidNotReceive().Add(Arg.Any<RefreshToken>());
    await repository.Received(1).SaveChangesAsync(Ct);
    await transaction.Received(1).CommitAsync(Ct);
}
```

## 8. Dedicated unit test run

2026-12-09, .NET SDK 10.0.404, Windows 11, from the repository root:

```
dotnet restore QuotesApi.slnx
dotnet build QuotesApi.slnx -c Release --no-restore
    Build succeeded.
        0 Warning(s)
        0 Error(s)

dotnet test QuotesApi/Quotes.Tests.Unit/Quotes.Tests.Unit.csproj -c Release --no-build
    Test run for C:\Users\Kavin\thinkschool-kavin\QuotesApi\Quotes.Tests.Unit\bin\Release\net10.0\Quotes.Tests.Unit.dll (.NETCoreApp,Version=v10.0)
    A total of 1 test files matched the specified pattern.
    Passed!  - Failed:     0, Passed:    91, Skipped:     0, Total:    91, Duration: 215 ms - Quotes.Tests.Unit.dll (net10.0)
```

| Measure | Value |
| --- | --- |
| Total | 91 |
| Passed | 91 |
| Failed | 0 |
| Skipped | 0 |
| Test execution duration (reported by the runner) | 215 ms |
| Overall command duration (wall clock, measured around `dotnet test`) | 2.81 s |

Per class (xUnit runner, `-class`): `QuoteTests` 31, `JwtLifetimeValidatorTests` 18, `PasswordHasherTests` 15, `RefreshTokenServiceTests` 16, `TokenServiceTests` 11.

## 9. Complete solution test results

Same day, with the CI workflow's test command:

```
dotnet test QuotesApi.slnx --configuration Release --no-build --logger "trx;LogFilePrefix=test-results" --results-directory <temp> --blame-hang-timeout 5m --blame-hang-dump-type none
    Passed!  - Failed: 0, Passed:  91, Skipped: 0, Total:  91, Duration: 270 ms - Quotes.Tests.Unit.dll (net10.0)
    Passed!  - Failed: 0, Passed:  26, Skipped: 0, Total:  26, Duration: 1 s    - Tests.Domain.dll (net10.0)
    Passed!  - Failed: 0, Passed: 337, Skipped: 0, Total: 337, Duration: 23 s   - QuotesApi.Tests.dll (net10.0)
```

**454 tests, all passed** (exit code 0, 27.39 s wall clock, three TRX files). Before this piece: 391 (54 domain + 337 API). Change: +63 new unit tests; 28 test cases moved from `Tests.Domain` (54 → 26) to `Quotes.Tests.Unit`; integration tests unchanged (337).

**CI.** `.github/workflows/ci.yml` runs `dotnet test QuotesApi.slnx`, and `Quotes.Tests.Unit` is now listed in `QuotesApi.slnx`, so CI discovers and runs it without any workflow change (locally the same command produced one TRX file per test project, three in total). The workflow was not changed. It has **not yet run on GitHub** for this branch (not pushed).

## 10. Unit tests versus integration tests

| | Unit tests (`Quotes.Tests.Unit`) | Integration tests (`QuotesApi.Tests`) |
| --- | --- | --- |
| Scope | One class; collaborators substituted | The whole app: routing, JwtBearer, policies, EF Core, SQLite |
| Dependencies | `Substitute.For<IClock>()`, substituted repository and transaction | Real repositories, a temporary SQLite file, `WebApplicationFactory`, `FakeClock` |
| Speed | 91 tests in 215 ms | 337 tests in about 23 s |
| Finds | Wrong decisions and boundaries (exclusive expiry, reuse before expiry, byte vs character limits) | Wrong wiring and real-world behaviour (a policy not applied, a migration losing data, a transaction not holding the lock, HTTP status codes) |
| Cannot find | Whether the parts are connected, SQL behaviour, concurrency in a real database | Pinpointing which rule broke; every branch is slow and awkward to reach over HTTP |

They complement each other; neither replaces the other. For example, `RefreshTokenServiceTests` proves the service rolls back and re-reads after a concurrency conflict; only `RefreshTokenApiTests` proves the conflict is actually raised by SQLite.

## 11. What I learned

- **Design for testability pays off later.** Because `RefreshTokenService` depends on interfaces (including EF Core's `IDbContextTransaction`) and on `IClock`, its most security-sensitive logic could be unit-tested without touching production code or mocking `DbSet`.
- **Substituting the clock makes time a test input.** `clock.UtcNow.Returns(first, second)` moves time between two calls instantly and deterministically; boundaries such as "exactly at expiry" become one `InlineData` row.
- **Interaction checks document intent.** `DidNotReceive().GetFamilyAsync(...)` on an expired token says, in code, that expiry alone must not revoke a session.
- **Tests must be shown to fail.** The mutation check found every injected bug; without it, green tests would only prove the tests run.
- **Move, do not copy.** Moving `QuoteTests` kept one source of truth and preserved its assertions instead of creating two drifting copies.
- **Licences are part of choosing a package.** Fluent Assertions 8 changed to a commercial licence, so the repository's 7.x line was kept.

## 12. What would break this

| Change | Effect |
| --- | --- |
| Checking `IsActive` before `WasReplaced` in `RefreshTokenService` | Reuse of an expired stale token would no longer revoke the family (caught: 4 tests) |
| Making either expiry check inclusive, or ignoring clock skew | Tokens accepted one instant too long or rejected inside the skew (caught) |
| Reading `DateTime.UtcNow` instead of `IClock` in a service | Timestamps no longer controllable; time-based tests fail (caught for `TokenService`) |
| Counting the password limit in characters | Multi-byte passwords over 72 bytes truncated by BCrypt (caught) |
| Logging the raw refresh token or its hash on reuse | Secrets in logs (caught by `RotateAsync_AlreadyRotatedToken_LogsASecurityEventWithoutTokensOrHashes`) |
| Adding a constructor or setup method that arranges shared state | Tests depend on hidden state and order; breaks the "no hidden arrangement" standard |
| Referencing `Microsoft.AspNetCore.Mvc.Testing`, SQLite or files from `Quotes.Tests.Unit` | It stops being a unit test project and becomes slow and order-dependent |
| Removing `Quotes.Tests.Unit/**` from `DefaultItemExcludes` in `QuotesApi.csproj` | The API project would try to compile the test files (build failure) |
| Removing the project from `QuotesApi.slnx` | CI would silently stop running it |
| Upgrading Fluent Assertions to 8.x without a licence decision | Licence terms change for the repository |

## 13. Known limitations

- **No dedicated validator classes exist**; the inline request checks in the login, refresh and logout endpoints are only covered by integration tests.
- **The SQLite write lock and true concurrency** are not unit-testable; the unit tests simulate a concurrency conflict with a substituted `SaveChangesAsync`, and the real behaviour stays covered by integration tests.
- **Two test-only reflection steps**: `User.Id` and `RefreshToken.User` have private setters (EF Core sets them), so tests set them through reflection to represent a loaded entity. The helpers look the properties up with `nameof`, so renaming either property is caught at compile time; removing the setter or changing its accessibility in a way reflection cannot use would only fail at runtime (the helpers would throw when the tests run).
- **Logger interaction** is checked through `ReceivedCalls()`, because `LogWarning` is an extension method over the generic `ILogger.Log<TState>`; the check depends on the message format.
- **`Tests.Domain` and `Quotes.Tests.Unit` both contain unit tests.** Only `QuoteTests` was moved; consolidating the remaining domain tests would be a separate change.
- **CI has not run this branch on GitHub yet** (not pushed).

## Review corrections

A Copilot review of `f10c7ff` reported 0 Critical, 0 High, 0 Medium and 6 Low findings. Independent PowerShell verification of `f10c7ff` (reported by the reviewer): Release build succeeded in 4.6 s; unit tests 84 passed, 0 failed, 0 skipped, 181 ms execution, 2.5056775 s command; complete solution 447 passed, 0 failed, 0 skipped, 25.1 s.

| Finding | Correction |
| --- | --- |
| L1 | `RevokeAsync_UnknownOrAlreadyRevokedToken_WritesNothing` acted twice in one test. Split into `RevokeAsync_AlreadyRevokedToken_KeepsOriginalRevocationAndWritesNothing` and `RevokeAsync_UnknownToken_WritesNothing`, each with its own Arrange, Act and Assert; every original assertion is kept (the unknown-token test also checks the hashed lookup). |
| L2 | Section 13 wrongly said renaming `User.Id` or `RefreshToken.User` fails only at runtime. The helpers use `nameof`, so a rename fails at compile time; only removing or changing the setter fails at runtime. |
| L3, L4 | Left unchanged as optional improvements, as decided in the review; no dependencies or production refactoring were added for them. |
| L5 | Added `JwtLifetimeValidatorTests.Validate_NotBeforeEqualToExpiry_IsNotAStructuralErrorAndFollowsTheClockRules` (5 cases). The structural check is strictly `nbf > exp`, so `nbf == exp` is not an invalid lifetime; the outcome then depends on the clock: with no skew it is not yet valid before that instant and expired at or after it (expiry is exclusive), so it is never accepted; with 120 s skew it is accepted at that instant and expired 121 s later. |
| L6 | Added `RefreshTokenServiceTests.RotateAsync_ConcurrencyConflictOnTheRetryToo_PropagatesAfterRollingBackBothTransactions`. As implemented, `RotateAsync` retries exactly once: a second `DbUpdateConcurrencyException` propagates to the caller, both transactions are rolled back (`RollbackAsync(CancellationToken.None)`) and disposed, neither is committed, and `DiscardChanges` is called once. |

Both new behaviour tests were shown to fail against a matching production mutant (table in section 6); production code is unchanged. Results after the corrections: 91 unit tests (215 ms execution, 2.81 s command) and 454 tests in the complete solution, all passing (sections 8 and 9).
