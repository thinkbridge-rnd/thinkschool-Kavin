using System.Text.Json.Serialization;

namespace QuotesApi.Models;

public sealed record LoginRequest(string? Email, string? Password);

// The names follow the OAuth 2.0 token response (RFC 6749, section 5.1).
public sealed record LoginResponse(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("refresh_token")] string RefreshToken,
    [property: JsonPropertyName("expires_in")] int ExpiresIn);
