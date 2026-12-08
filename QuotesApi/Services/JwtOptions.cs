namespace QuotesApi.Services;

// Bound from the "Jwt" configuration section. SigningKey is a secret: it comes
// from User Secrets or the Jwt__SigningKey environment variable, never from a
// committed file.
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";
    public const int MinimumSigningKeyBytes = 32; // 256 bits, required for HS256

    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;

    // Base64-encoded random bytes.
    public string SigningKey { get; set; } = string.Empty;

    public int AccessTokenMinutes { get; set; } = 15;

    // Each refresh token, including every replacement, lives this long from when it is issued.
    public int RefreshTokenDays { get; set; } = 7;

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
