namespace QuotesApi.Services;

// Bound from the "Jwt" configuration section. SigningKey is a secret: it comes
// from User Secrets or the Jwt__SigningKey environment variable, never from a
// committed file. Properties are init-only: once bound and validated, no code can
// change the values that tokens are signed and validated with.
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
