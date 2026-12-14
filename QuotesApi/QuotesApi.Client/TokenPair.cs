namespace QuotesApi.Client;

// An immutable access/refresh pair. Both tokens change together by replacing the whole
// object, so a reader can never see an access token from one pair and a refresh token
// from another. ToString is overridden because a record would print both tokens.
public sealed record TokenPair(string AccessToken, string RefreshToken, DateTimeOffset AccessTokenExpiresAt)
{
    // Set after a refresh whose outcome is unknown. The refresh token may already be
    // consumed, so it must never be sent again.
    public bool RefreshUncertain { get; init; }

    public override string ToString() => "TokenPair { tokens redacted }";
}
