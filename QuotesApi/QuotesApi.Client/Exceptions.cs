namespace QuotesApi.Client;

// The server rejected the refresh token (or there is no session): the caller must log in again.
public sealed class LoginRequiredException()
    : Exception("The session is no longer valid. Log in again.");

// The refresh outcome is unknown (network error, timeout, 5xx, bad body). The stored
// session is kept and the call is not repeated: the server may already have rotated the
// token, and resending the old one would count as reuse.
public sealed class TokenRefreshFailedException(string message, Exception? inner = null)
    : Exception(message, inner);
