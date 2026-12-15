using System.Text.Json.Serialization;

namespace QuotesApi.Client;

// Wire shapes of the existing /api/auth contract (RFC 6749 names).
internal sealed record LoginBody(
    [property: JsonPropertyName("email")] string Email,
    [property: JsonPropertyName("password")] string Password);

internal sealed record RefreshBody(
    [property: JsonPropertyName("refresh_token")] string RefreshToken);

internal sealed record TokenResponse(
    [property: JsonPropertyName("access_token")] string? AccessToken,
    [property: JsonPropertyName("refresh_token")] string? RefreshToken,
    [property: JsonPropertyName("expires_in")] int ExpiresIn);
