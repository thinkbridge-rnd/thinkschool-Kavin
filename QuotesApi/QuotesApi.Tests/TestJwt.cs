using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace QuotesApi.Tests;

// Builds tokens for negative tests: wrong key, issuer, audience, algorithm or times.
internal static class TestJwt
{
    // Uses the real JWT library. Every value defaults to what the API accepts, so
    // each test changes only the one thing it is checking.
    public static string Create(
        QuotesApiFactory factory,
        byte[]? key = null,
        string algorithm = SecurityAlgorithms.HmacSha256,
        string issuer = QuotesApiFactory.Issuer,
        string audience = QuotesApiFactory.Audience,
        TimeSpan? notBeforeOffset = null,
        TimeSpan? lifetime = null,
        bool includeExpiry = true)
    {
        var now = factory.Clock.UtcNow.UtcDateTime;

        // Without this the library would add iat, nbf and exp from the real clock.
        var handler = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false };

        return handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Subject = new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, "1")]),
            IssuedAt = now,
            NotBefore = now + (notBeforeOffset ?? TimeSpan.Zero),
            Expires = includeExpiry ? now + (lifetime ?? TimeSpan.FromMinutes(15)) : null,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key ?? factory.SigningKey), algorithm)
        });
    }

    // Builds the token by hand, for shapes the library refuses to create:
    // "alg":"none" with no signature, or an expiry before the not-before time.
    public static string CreateRaw(Dictionary<string, object> payload, byte[]? hs256Key)
    {
        var header = new Dictionary<string, string> { ["alg"] = hs256Key is null ? "none" : "HS256", ["typ"] = "JWT" };
        var signingInput = $"{Encode(JsonSerializer.SerializeToUtf8Bytes(header))}.{Encode(JsonSerializer.SerializeToUtf8Bytes(payload))}";
        var signature = hs256Key is null ? [] : HMACSHA256.HashData(hs256Key, Encoding.ASCII.GetBytes(signingInput));
        return $"{signingInput}.{Encode(signature)}";
    }

    public static Dictionary<string, object> ValidPayload(QuotesApiFactory factory)
    {
        var now = factory.Clock.UtcNow.ToUnixTimeSeconds();
        return new Dictionary<string, object>
        {
            ["iss"] = QuotesApiFactory.Issuer,
            ["aud"] = QuotesApiFactory.Audience,
            ["sub"] = "1",
            ["iat"] = now,
            ["nbf"] = now,
            ["exp"] = now + 900
        };
    }

    private static string Encode(byte[] bytes) => Base64Url.EncodeToString(bytes);
}
