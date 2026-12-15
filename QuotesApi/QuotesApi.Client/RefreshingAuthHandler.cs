using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace QuotesApi.Client;

// Adds the bearer token and keeps it fresh:
//  - proactive: refreshes when the access token is within RefreshMargin of expiry;
//  - reactive:  on a 401, refreshes and retries once, but only requests that are safe to
//               repeat: GET, HEAD, OPTIONS, PUT, DELETE with no body or a small known-length one.
//               A POST is never replayed;
//               it relies on the proactive refresh instead.
// Refreshes are single-flight and re-check the stored pair inside the lock, so concurrent
// requests share one refresh and never present a refresh token that was already replaced.
// A server refresh token is single use: a second use is reuse and revokes the session.
public sealed class RefreshingAuthHandler : DelegatingHandler
{
    private const string AuthPathPrefix = "/api/auth/";
    private const string RefreshPath = "/api/auth/refresh";

    private readonly InMemoryTokenStore _store;
    private readonly RefreshingAuthOptions _options;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    // Request bodies larger than this are sent once and never replayed (they would have to
    // be held in memory for a retry).
    private const long MaxReplayBodyBytes = 1024 * 1024;

    public RefreshingAuthHandler(InMemoryTokenStore store, RefreshingAuthOptions options)
        : this(store, options, new SocketsHttpHandler { AllowAutoRedirect = false })
    {
    }

    // The inner pipeline must not follow redirects: a followed 307/308 would resend the
    // bearer header, or the refresh-token body, to whatever host the server names.
    public RefreshingAuthHandler(InMemoryTokenStore store, RefreshingAuthOptions options, HttpMessageHandler innerHandler)
        : base(innerHandler)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _options = Validate(options);
        RejectAutomaticRedirects(innerHandler);
    }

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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _refreshGate.Dispose();
        base.Dispose(disposing);
    }

    // `used` is the pair the caller just saw. Under the lock the store is read again: if it
    // changed, another request already refreshed and that result is reused.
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

    internal static TokenPair? ToPair(TokenResponse? body, TimeProvider timeProvider) =>
        body is { AccessToken: { Length: > 0 } access, RefreshToken: { Length: > 0 } refresh, ExpiresIn: > 0 }
            ? new TokenPair(access, refresh, timeProvider.GetUtcNow().AddSeconds(body.ExpiresIn))
            : null;

    private bool IsNearExpiry(TokenPair pair) =>
        pair.AccessTokenExpiresAt - _options.RefreshMargin <= _options.TimeProvider.GetUtcNow();

    private Task<HttpResponseMessage> SendWithTokenAsync(HttpRequestMessage request, string accessToken, CancellationToken ct)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return base.SendAsync(request, ct);
    }

    private bool IsTrustedOrigin(Uri uri) =>
        uri.IsAbsoluteUri
        && uri.Scheme == _options.BaseAddress.Scheme
        && uri.Port == _options.BaseAddress.Port
        && string.Equals(uri.Host, _options.BaseAddress.Host, StringComparison.OrdinalIgnoreCase);

    // Replay needs an idempotent method and a body that can be sent twice: none, or one whose
    // length is known and small enough to buffer. A streaming or unknown-length body is sent
    // once and its 401 is returned to the caller.
    private static bool IsSafeToReplay(HttpRequestMessage request)
    {
        var method = request.Method;
        var idempotent = method == HttpMethod.Get || method == HttpMethod.Head || method == HttpMethod.Options
            || method == HttpMethod.Put || method == HttpMethod.Delete;

        return idempotent
            && (request.Content is null || request.Content.Headers.ContentLength is { } length and <= MaxReplayBodyBytes);
    }

    private static void RejectAutomaticRedirects(HttpMessageHandler handler)
    {
        for (HttpMessageHandler? current = handler; current is not null; current = (current as DelegatingHandler)?.InnerHandler)
        {
            if (current is SocketsHttpHandler { AllowAutoRedirect: true } or HttpClientHandler { AllowAutoRedirect: true })
                throw new ArgumentException("The inner handler must set AllowAutoRedirect = false so a redirect cannot carry credentials to another host.", nameof(handler));
        }
    }

    // HttpClient marks a message as sent, so the retry needs a new one. The (buffered)
    // content is shared and is disposed with the caller's request.
    private static HttpRequestMessage CloneWithoutAuthorization(HttpRequestMessage original)
    {
        var clone = new HttpRequestMessage(original.Method, original.RequestUri)
        {
            Version = original.Version,
            VersionPolicy = original.VersionPolicy,
            Content = original.Content
        };

        foreach (var header in original.Headers)
        {
            if (!header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        foreach (var option in original.Options)
            ((IDictionary<string, object?>)clone.Options)[option.Key] = option.Value;

        return clone;
    }

    private static RefreshingAuthOptions Validate(RefreshingAuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var address = options.BaseAddress;
        if (!address.IsAbsoluteUri)
            throw new ArgumentException("BaseAddress must be absolute.", nameof(options));

        // A bearer token over plain HTTP is readable on the network; allow it only for loopback.
        if (address.Scheme != Uri.UriSchemeHttps && !address.IsLoopback)
            throw new ArgumentException("BaseAddress must use https unless it is a loopback address.", nameof(options));

        if (options.RefreshMargin < TimeSpan.Zero || options.RefreshTimeout <= TimeSpan.Zero)
            throw new ArgumentException("RefreshMargin must not be negative and RefreshTimeout must be positive.", nameof(options));

        return options;
    }
}
