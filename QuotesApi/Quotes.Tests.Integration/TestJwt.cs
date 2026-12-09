using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Authorization;

namespace Quotes.Tests.Integration;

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
        bool includeExpiry = true,
        string subject = "1",
        bool includeEditPermission = true)
    {
        var now = factory.Clock.UtcNow.UtcDateTime;

        // Like TokenService, the token carries the edit permission unless a test is
        // checking what happens without it (for example a token issued before Day 3 piece 2).
        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, subject) };
        if (includeEditPermission)
            claims.Add(new Claim(QuotesClaimTypes.Permission, QuotesPermissions.Edit));

        // Without this the library would add iat, nbf and exp from the real clock.
        var handler = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false };

        return handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = now,
            NotBefore = now + (notBeforeOffset ?? TimeSpan.Zero),
            Expires = includeExpiry ? now + (lifetime ?? TimeSpan.FromMinutes(15)) : null,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key ?? factory.SigningKey), algorithm)
        });
    }

    public const string DefaultEntraScope = "Quotes.Write";
    public const string DefaultEntraObjectId = "00000000-0000-4000-8000-0000000000aa";

    // Builds an access token shaped like an Entra ID v2 token, signed with the
    // factory's in-memory RSA key. By default it is a delegated token with the
    // Quotes.Write scope that the API accepts; each test changes one thing.
    // Pass scopes: null for an application token (no "scp" claim).
    // nbf = now + notBeforeOffset and exp = now + lifetime (both from the clock's "now").
    public static string CreateEntra(
        QuotesApiFactory factory,
        string? scopes = DefaultEntraScope,
        string[]? roles = null,
        string issuer = QuotesApiFactory.EntraIssuer,
        string audience = QuotesApiFactory.EntraClientId,
        string? tenantId = QuotesApiFactory.EntraTenantId,
        string? version = "2.0",
        string? clientAppId = QuotesApiFactory.EntraClientAppId,
        string? objectId = DefaultEntraObjectId,
        string subject = "entra-subject",
        IReadOnlyDictionary<string, object>? extraClaims = null,
        SecurityKey? key = null,
        string algorithm = SecurityAlgorithms.RsaSha256,
        TimeSpan? notBeforeOffset = null,
        TimeSpan? lifetime = null,
        bool includeExpiry = true)
    {
        var now = factory.Clock.UtcNow.UtcDateTime;
        var handler = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false };

        var claims = new Dictionary<string, object>
        {
            ["sub"] = subject
        };
        if (objectId is not null) claims["oid"] = objectId;
        foreach (var (type, value) in extraClaims ?? new Dictionary<string, object>())
            claims[type] = value;
        if (clientAppId is not null) claims["azp"] = clientAppId;
        if (tenantId is not null) claims["tid"] = tenantId;
        if (version is not null) claims["ver"] = version;
        if (scopes is not null) claims["scp"] = scopes;
        if (roles is not null) claims["roles"] = roles;

        return handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = claims,
            IssuedAt = now,
            NotBefore = now + (notBeforeOffset ?? TimeSpan.Zero),
            Expires = includeExpiry ? now + (lifetime ?? TimeSpan.FromHours(1)) : null,
            SigningCredentials = new SigningCredentials(key ?? factory.EntraSigningKey, algorithm)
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
