namespace QuotesApi.Client;

public sealed class RefreshingAuthOptions
{
    // The only origin (scheme, host, port) that may receive a bearer token.
    public required Uri BaseAddress { get; init; }

    // Refresh this long before the access token expires, so a request is not sent with a
    // token that expires in flight.
    public TimeSpan RefreshMargin { get; init; } = TimeSpan.FromSeconds(30);

    // Upper bound for the refresh call. It is deliberately not tied to the caller's
    // cancellation: abandoning a refresh after the server rotated the token would lose the
    // new refresh token, and the next refresh would then count as reuse.
    public TimeSpan RefreshTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}
