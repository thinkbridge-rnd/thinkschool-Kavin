# Day 2 Piece 7: Refresh tokens with rotation (correction: automatic client-side refresh)

Original work: PR #7 `day2-refresh-token-rotation`, merge commit `488a5ac`, implementation commit `ea6fe05`.
This correction: [PR #36](https://github.com/thinkbridge-rnd/thinkschool-Kavin/pull/36), branch `fix/day2-refresh-rotation`.

## Objective
Mentor feedback: *"Implementation not matching the requirement. looks token not refreshing automatically as per the code"*.

## What was missing
The server side was already complete: 15-minute access token, 7-day refresh token stored as a SHA-256 hash, rotation with `ReplacedByToken`, token families, reuse detection that revokes the family, atomic rotation, logout. Nothing in the repository ever *called* `/api/auth/refresh`: there was no client, so nothing refreshed an expired access token automatically. This piece adds that client. The backend, JWT settings, Entra authentication, API contracts and ownership checks are unchanged.

Server-side rotation and client-side automatic refresh are different things: rotation is what the server does when `/refresh` is called; automatic refresh is the caller noticing expiry and calling it.

## Implementation summary
New library [`QuotesApi.Client`](../../QuotesApi/QuotesApi.Client/) (no packages, no reference to the server project):

| File | Role |
|---|---|
| [`RefreshingAuthHandler.cs`](../../QuotesApi/QuotesApi.Client/RefreshingAuthHandler.cs) | `DelegatingHandler`: bearer header, proactive and reactive refresh, single flight, one retry |
| [`InMemoryTokenStore.cs`](../../QuotesApi/QuotesApi.Client/InMemoryTokenStore.cs) | In memory only; the pair is one immutable object swapped atomically |
| [`TokenPair.cs`](../../QuotesApi/QuotesApi.Client/TokenPair.cs) | Access token, refresh token, expiry; `ToString` is redacted |
| [`RefreshingAuthOptions.cs`](../../QuotesApi/QuotesApi.Client/RefreshingAuthOptions.cs) | Trusted base address, refresh margin (30 s), refresh timeout (15 s), `TimeProvider` |
| [`QuotesApiLogin.cs`](../../QuotesApi/QuotesApi.Client/QuotesApiLogin.cs), [`Exceptions.cs`](../../QuotesApi/QuotesApi.Client/Exceptions.cs), [`AuthDtos.cs`](../../QuotesApi/QuotesApi.Client/AuthDtos.cs) | Login helper, `LoginRequiredException`, `TokenRefreshFailedException`, wire DTOs |

Runnable demo: [`QuotesApi.Client.Example`](../../QuotesApi/QuotesApi.Client.Example/Program.cs). Tests: [`AutomaticRefreshClientTests.cs`](../../QuotesApi/Quotes.Tests.Integration/AutomaticRefreshClientTests.cs). The two new projects are deliberately not in `QuotesApi.slnx`: the CI guard treats every solution project except `QuotesApi.csproj` as a test project. The client is built and its tests run through the project reference from `Quotes.Tests.Integration`; the example builds on its own (`dotnet build QuotesApi/QuotesApi.Client.Example/QuotesApi.Client.Example.csproj`). Both folders are excluded from the API project's compile globs in `QuotesApi.csproj`.

## Architecture decisions
- **Proactive and reactive.** The token is refreshed when within 30 s of expiry; a 401 also triggers a refresh (clock skew between client and server).
- **Single flight with a second check inside the lock.** The refresh token is single use. Two concurrent refreshes with the same token would be reuse and would revoke the session, so requests queue on a `SemaphoreSlim` and re-read the store inside it; a request that finds a newer pair uses it.
- **At most one retry, and only when replay is safe.** The method must be idempotent (GET, HEAD, OPTIONS, PUT, DELETE) and the body must be absent or of known length up to 1 MiB (it is buffered so the same bytes are sent again). A streaming or unknown-length body, an oversized body and every POST are sent once; their 401 is returned to the caller. A POST relies on the proactive refresh. A second 401 is returned as it is.
- **TRACE is rejected** (`NotSupportedException`, nothing sent): a server that honours TRACE echoes the request headers, bearer token included.
- **Redirects are never followed with credentials.** The handler does not follow redirects itself (a 3xx is handed back, or counts as a failed refresh), and its constructor throws if the inner pipeline would (`SocketsHttpHandler` or `HttpClientHandler` with `AllowAutoRedirect = true`, also when wrapped). The two-argument constructor builds a safe `SocketsHttpHandler`. A followed 307/308 would otherwise resend the bearer header or the refresh-token body to another host. A custom inner handler type the client cannot inspect is the caller's responsibility.
- **No recursion.** `/api/auth/*` requests bypass the refresh logic, and the refresh call itself goes through `base.SendAsync`.
- **Ambiguous refresh failures end the refresh ability.** A network error, timeout, redirect, any non-401 error status or an unusable body means the server may already have rotated the token. The call is not retried, and the stored pair is marked `RefreshUncertain`: its refresh token is never sent again, because that would count as reuse and revoke the session. The caller gets `TokenRefreshFailedException`; the access token keeps working until it expires; the next refresh attempt clears the session and throws `LoginRequiredException` (log in again). A 401 from `/refresh` clears the session at once.
- **Cancellation.** Callers can cancel while waiting for a refresh, before it and after it. The refresh call itself is bounded by `RefreshTimeout`, not by the caller's token, so cancelling never discards a rotated refresh token. A cancelled caller can therefore wait up to `RefreshTimeout` for an in-flight refresh to finish.
- **Host safety.** A request to any origin other than `BaseAddress` throws before a token is attached. A non-HTTPS, non-loopback `BaseAddress` is rejected. The demo disables automatic redirects.
- **Not the same as immediate JWT invalidation.** Revoking a refresh-token family stops further refreshing. An access token already issued stays valid until its own `exp` (at most 15 minutes). The reuse test asserts this.

## Refresh endpoint (existing, unchanged), `AuthEndpointExtensions.cs` lines 56-78
```csharp
        // The refresh token is the credential, so no access token is needed. An
        // expired access token is the normal reason to call this.
        group.MapPost("/refresh", async (
            RefreshTokenRequest request,
            RefreshTokenService refreshTokens,
            TokenService tokens,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.RefreshToken))
                return MissingRefreshToken();

            // Rotates on success. Unknown, expired, revoked and reused tokens all
            // return null; a reused token has also had its whole family revoked.
            var rotation = await refreshTokens.RotateAsync(request.RefreshToken, ct);
            if (rotation is null)
                return InvalidRefreshToken();

            return Results.Ok(new LoginResponse(
                tokens.CreateAccessToken(rotation.User),
                rotation.RefreshToken,
                tokens.AccessTokenLifetimeSeconds));
        })
        .AllowAnonymous();
```

## Automatic-refresh client, `RefreshingAuthHandler.cs`
`SendAsync` (lines 45-81):
```csharp
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        // TRACE makes a server echo the request back, headers included, so the bearer token
        // would come back in a response body.
        if (request.Method == HttpMethod.Trace)
            throw new NotSupportedException("TRACE is not supported: it echoes request headers, including the bearer token.");

        var uri = request.RequestUri ?? throw new InvalidOperationException("The request has no absolute URI.");

        // Checked first, so no code path below can attach a token to another host.
        if (!IsTrustedOrigin(uri))
            throw new InvalidOperationException($"Refusing to send credentials to untrusted origin {uri.Scheme}://{uri.Host}:{uri.Port}.");

        // login, refresh and logout are anonymous. Sending them straight down the pipeline
        // (never through the refresh logic) is what prevents refresh recursion.
        if (uri.AbsolutePath.StartsWith(AuthPathPrefix, StringComparison.OrdinalIgnoreCase))
            return await base.SendAsync(request, ct);

        var pair = _store.Current ?? throw new LoginRequiredException();
        var canRetry = IsSafeToReplay(request);
        if (canRetry && request.Content is not null)
            await request.Content.LoadIntoBufferAsync(ct); // known to be small; makes the body re-readable

        if (IsNearExpiry(pair))
            pair = await RefreshAsync(pair, ct);

        var response = await SendWithTokenAsync(request, pair.AccessToken, ct);
        if (response.StatusCode != HttpStatusCode.Unauthorized || !canRetry)
            return response;

        // Exactly one retry. A second 401 is returned to the caller as it is.
        response.Dispose();
        pair = await RefreshAsync(pair, ct);
        var retry = CloneWithoutAuthorization(request);
        return await SendWithTokenAsync(retry, pair.AccessToken, ct);
    }
```
`RefreshAsync` (lines 92-117):
```csharp
    private async Task<TokenPair> RefreshAsync(TokenPair used, CancellationToken ct)
    {
        await _refreshGate.WaitAsync(ct);
        try
        {
            var current = _store.Current ?? throw new LoginRequiredException();

            // An earlier refresh ended with an unknown outcome, so this refresh token may
            // already be consumed. Presenting it again would count as reuse and revoke the
            // whole session on the server; a new login is the only safe way forward.
            if (current.RefreshUncertain)
            {
                _store.ClearIf(current);
                throw new LoginRequiredException();
            }

            if (!ReferenceEquals(current, used) && !IsNearExpiry(current))
                return current;

            return await RequestNewPairAsync(current);
        }
        finally
        {
            _refreshGate.Release();
        }
    }
```
`RequestNewPairAsync` (lines 119-159):
```csharp
    private async Task<TokenPair> RequestNewPairAsync(TokenPair current)
    {
        using var timeout = new CancellationTokenSource(_options.RefreshTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_options.BaseAddress, RefreshPath))
        {
            Content = JsonContent.Create(new RefreshBody(current.RefreshToken))
        };

        try
        {
            // base.SendAsync, not this handler: the refresh call must not be refreshed itself.
            using var response = await base.SendAsync(request, timeout.Token);

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                // Rejected: expired, revoked, unknown or reused. Only this session is cleared.
                _store.ClearIf(current);
                throw new LoginRequiredException();
            }

            if (!response.IsSuccessStatusCode)
                throw new TokenRefreshFailedException($"Refresh failed with status {(int)response.StatusCode}.");

            var next = ToPair(await response.Content.ReadFromJsonAsync<TokenResponse>(timeout.Token), _options.TimeProvider)
                ?? throw new TokenRefreshFailedException("Refresh returned an unusable token response.");

            // Both tokens in one swap. If a newer login replaced the session meanwhile, keep that one.
            return _store.Replace(current, next) ? next : _store.Current ?? throw new LoginRequiredException();
        }
        catch (Exception ex) when (ex is not LoginRequiredException)
        {
            // Network error, timeout, redirect, 5xx or unusable body: the request may have
            // reached the server and rotated the token. Mark this pair so its refresh token
            // is never sent again. The access token keeps working until it expires.
            _store.Replace(current, current with { RefreshUncertain = true });

            if (ex is TokenRefreshFailedException)
                throw;
            throw new TokenRefreshFailedException("Refresh outcome unknown; log in again once the access token expires.", ex);
        }
    }
```

## Reuse-detection test, `AutomaticRefreshClientTests.cs` lines 138-166
```csharp
    [Fact]
    public async Task ReusedRefreshToken_RevokesTheFamilyAndTheLatestRefreshTokenBecomesUnusable()
    {
        var session = await LoginSessionAsync();
        var first = session.Store.Current!;
        _factory.Clock.Advance(NearExpiry);
        using var refreshed = await session.Client.DeleteAsync(ProtectedUrl, Ct); // client rotates t1 -> t2
        var second = session.Store.Current!;

        // Someone replays the replaced token t1: reuse detection revokes the whole family.
        using var plain = _factory.CreateClient();
        using var replay = await PostRefreshAsync(plain, first.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        // The latest token t2 was never replayed, yet it is now unusable.
        using var latest = await PostRefreshAsync(plain, second.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, latest.StatusCode);
        Assert.Equal(0, (await GetAllTokensAsync()).Count(t => t.IsActive(_factory.Clock.UtcNow)));

        // Family revocation does not invalidate JWT access tokens already issued: the access
        // token from t2's response still works until it expires. Only refreshing is cut off.
        using var stillValid = await SendRawDeleteAsync(plain, second.AccessToken);
        Assert.Equal(HttpStatusCode.NotFound, stillValid.StatusCode);

        // When that access token nears expiry the client tries t2, is rejected and needs a login.
        _factory.Clock.Advance(NearExpiry);
        await Assert.ThrowsAsync<LoginRequiredException>(() => session.Client.DeleteAsync(ProtectedUrl, Ct));
        Assert.Null(session.Store.Current);
    }
```
The server-side tests remain: `RefreshTokenApiTests.Reuse_ThenTheLatestTokenIsRejected` and `Reuse_OfAReplacedToken_RevokesTheEntireFamilyAndPreservesTheChain`.

## Run the demo yourself
The demo needs a 1-minute access token, otherwise you would wait 15 minutes. No endpoint that returns 200 for an authenticated caller can be repeated on the same data, so the demo creates its own data as the logged-in user: one collection, then in each round one new quote that it adds to that collection. The protected call is `POST /api/collections/{id}/items`, which answers 200 only for the authenticated owner. PowerShell, from the repository root. The signing key and password are generated for the process and nothing is stored in the repository.

```powershell
# Terminal 1: API on port 5299 with a 1-minute access token and a throwaway database
$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:ASPNETCORE_URLS = "http://localhost:5299"
$env:Jwt__AccessTokenMinutes = "1"
$env:Jwt__SigningKey = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
$env:ConnectionStrings__DefaultConnection = "Data Source=$env:TEMP\quotes-demo.db"
$env:SeedUser__Email = "demo@example.test"
$env:SeedUser__Password = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(18))
$env:SeedUser__Password        # shows the password to use in terminal 2
dotnet run --no-launch-profile --project QuotesApi/QuotesApi.csproj

# Terminal 2: 8 rounds, 20 s apart (about 2.5 minutes)
$env:QUOTES_API_URL = "http://localhost:5299"
$env:QUOTES_EMAIL = "demo@example.test"
$env:QUOTES_PASSWORD = "<the SeedUser__Password value from terminal 1>"
dotnet run --project QuotesApi/QuotesApi.Client.Example/QuotesApi.Client.Example.csproj
```

Actual output of one local Release run after the corrections (throwaway API on port 5299; times are UTC). Every protected call returns 200, before and after each automatic `POST /api/auth/refresh`, which happens 30 s before expiry and moves the expiry forward by 40 s. The POSTs are not replayed, so each refresh comes before the request is sent and there is never a 401.
```text
  -> POST /api/auth/login 200
Logged in. Access token expires at 17:01:19Z.
  -> POST /api/collections 201
Created collection 1 (owned by this user).
  -> POST /api/quotes 201
  -> POST /api/collections/1/items 200
Round 1: add quote 1 to collection 1 returned 200. Access token expires at 17:01:19Z.
  -> POST /api/quotes 201
  -> POST /api/collections/1/items 200
Round 2: add quote 2 to collection 1 returned 200. Access token expires at 17:01:19Z.
  -> POST /api/auth/refresh 200
  -> POST /api/quotes 201
  -> POST /api/collections/1/items 200
Round 3: add quote 3 to collection 1 returned 200. Access token expires at 17:01:59Z.
  -> POST /api/quotes 201
  -> POST /api/collections/1/items 200
Round 4: add quote 4 to collection 1 returned 200. Access token expires at 17:01:59Z.
  -> POST /api/auth/refresh 200
  -> POST /api/quotes 201
  -> POST /api/collections/1/items 200
Round 5: add quote 5 to collection 1 returned 200. Access token expires at 17:02:39Z.
  -> POST /api/quotes 201
  -> POST /api/collections/1/items 200
Round 6: add quote 6 to collection 1 returned 200. Access token expires at 17:02:39Z.
  -> POST /api/auth/refresh 200
  -> POST /api/quotes 201
  -> POST /api/collections/1/items 200
Round 7: add quote 7 to collection 1 returned 200. Access token expires at 17:03:19Z.
  -> POST /api/quotes 201
  -> POST /api/collections/1/items 200
Round 8: add quote 8 to collection 1 returned 200. Access token expires at 17:03:19Z.
```
Tokens are never printed.

## Verification commands
```bash
dotnet test QuotesApi/Quotes.Tests.Integration/Quotes.Tests.Integration.csproj --configuration Release --filter "FullyQualifiedName~AutomaticRefreshClientTests"
dotnet restore QuotesApi.slnx
dotnet build QuotesApi.slnx --configuration Release --no-restore
dotnet test QuotesApi.slnx --configuration Release --no-build --logger "trx;LogFilePrefix=test-results" --results-directory TestResults --blame-hang-timeout 5m --blame-hang-dump-type none
```

## Actual test results
**GitHub CI (final run on PR #36, commit `40aea30`): all three checks passed.**
- Build and test (.NET 10, Release): pass, 1m 33s.
- SQL Server 2022 integration tests (Testcontainers): pass, 1m 40s.
- Coverage gate: pass, **98.38% line coverage** (2872 of 2919 lines; minimum 70%).
- **838 tests passed, 0 failed**: `Tests.Domain` 29, `Quotes.Tests.Unit` 306, `Quotes.Tests.Integration` 475, `Quotes.Tests.SqlServer` 28. The integration count is 446 existing plus the **29 new refresh tests** (21 in `AutomaticRefreshClientTests`, 8 in `RefreshingAuthHandlerSafetyTests`).
- CI links: [pull_request run](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/49346420611), [push run](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/49346406920).
- An earlier CI run on commit `f34e1ae` failed in the step "Check every test project is run", because the CI guard counts every solution project except `QuotesApi.csproj` as a test project and the two new non-test projects had been added to `QuotesApi.slnx`. They were removed from the solution in `40aea30`; the workflow was not changed. No test ran in that failed run.

**Local evidence (Release, before the CI run).**

**After the corrections:**
- Release build of `QuotesApi.slnx`: 0 warnings, 0 errors.
- `AutomaticRefreshClientTests` + `RefreshingAuthHandlerSafetyTests`: **29 passed, 0 failed** (5 s): 21 client tests (the ambiguous-failure test is now a 5-case theory) and 8 scripted-server safety tests.
- Demo run: 8 rounds, every `POST /api/collections/1/items` returned 200, with three automatic refreshes in between (output above).

**Earlier regression evidence, reused (before these corrections).** Its scope: the server and every other test project are unchanged since, so it still covers them; it does not cover the client changes above, which the 29 tests cover.
- `Tests.Domain` 29/29, `Quotes.Tests.Unit` 306/306, `Quotes.Tests.Integration` 463/463 (446 existing plus the 17 client tests of that time). The integration project now holds 446 + 29 = 475 tests; the full integration run was not repeated.
- `Quotes.Tests.SqlServer` 0/28 locally: every test stopped with `Failed to connect to Docker endpoint at 'npipe://./pipe/docker_engine'` because Docker was not running on that machine. Superseded by CI, where all 28 passed.
- Mutation check (once, on the inside-the-lock re-check): both concurrency cases failed with the check removed. Not repeated.

| Requirement | Test |
|---|---|
| Access token expires and is rejected | `AccessToken_AfterFifteenMinutes_IsRejectedByTheServer` |
| Automatic refresh, request succeeds | `ExpiredAccessToken_IsRefreshedAutomaticallyAndTheRequestSucceeds`, `NearExpiryAccessToken_IsRefreshedBeforeTheRequestIsSent` |
| Replacement pair stored correctly | `Refresh_StoresBothReplacementTokensAndTheServerRecordsTheChain` |
| Concurrent requests, one refresh | `ConcurrentRequestsWithAnExpiredToken_TriggerExactlyOneRefresh` (proactive and reactive) |
| Reuse revokes the family, latest token unusable | `ReusedRefreshToken_RevokesTheFamilyAndTheLatestRefreshTokenBecomesUnusable` |
| Failed refresh needs login, no loop | `RejectedRefreshToken_RequiresLoginAndDoesNotLoop` (both paths) |
| Ambiguous failure never reuses the refresh token | `AmbiguousRefreshFailure_NeverPresentsThePossiblyConsumedRefreshTokenAgain` (network error, response lost after the server rotated, 500, malformed body, timeout) |
| No POST replay | `Post_AfterA401_IsNotReplayed`, `Post_WithANearExpiryToken_RefreshesFirstThenSendsOnce` |
| PUT/DELETE replay only when safe | `Put_WithASmallBody_IsReplayedOnceWithTheSameBodyAndTheNewToken`, `Delete_ThatKeepsGetting401_IsRetriedExactlyOnce`, `Put_WithAStreamingBodyOfUnknownLength_IsSentOnceAndNotReplayed`, `Put_WithABodyOverTheReplayLimit_IsSentOnceAndNotReplayed` |
| TRACE rejected | `Trace_IsRejectedBeforeAnythingIsSent` |
| Redirects cannot carry credentials | `CrossOriginRedirect_OnAProtectedRequest_IsNotFollowedAndNoTokenLeaves`, `CrossOriginRedirect_OnTheRefreshCall_IsNotFollowedAndTheRefreshBodyNeverLeaves`, `InnerHandler_ThatFollowsRedirects_IsRejected` |
| Untrusted host, insecure address | `Request_ToAnotherHost_IsRefusedAndNoTokenIsSent`, `Options_ForAPlainHttpNonLoopbackAddress_AreRejected` |
| Cancellation | `Cancellation_BeforeTheCall_ThrowsAndKeepsTheSession`, `Cancellation_WhileWaitingBehindARefresh_ThrowsWithoutStartingASecondRefresh`, `Cancellation_WhileTheRefreshIsInFlight_StillStoresTheRotatedPair` |

## Known limitations
- The token store is in memory: a restart means a new login. Logout is not part of the client (the server endpoint exists).
- After an ambiguous refresh failure the user must log in again even if the server never received the request; the client cannot tell, and the safe choice is to never resend the token.
- The redirect protection is tested with a scripted server and a constructor guard; it was not exercised against a real redirecting HTTP server. The 1 MiB replay limit is a fixed constant.
- If the client's clock runs ahead of or behind the server's, the client relies on the reactive 401 path for idempotent requests (covered by the tests); a POST would get a 401.
- `Cancellation_WhileWaitingBehindARefresh_…` cancels a waiter right after starting it. Whether it is cancelled while waiting for the lock or just before reaching it, the asserted outcome (cancelled, still exactly one refresh) is the same.
- Server behaviour is unchanged and strict: two simultaneous refreshes that share one refresh token (for example two client instances) still count as reuse.
- Entra ID tokens are not refreshed by this client; it targets the internal JWT flow only.

## What would break this
Removing the re-check inside the lock (the mutation above), calling `/refresh` from two places with the same token, replaying a POST after a 401, passing an inner handler that follows redirects (rejected at construction), or pointing `BaseAddress` at plain HTTP on a real network.
