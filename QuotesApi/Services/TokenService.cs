using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Authorization;
using QuotesApi.Models;

namespace QuotesApi.Services;

public sealed class TokenService
{
    private readonly JwtOptions _options;
    private readonly IClock _clock;
    private readonly SigningCredentials _signingCredentials;
    private readonly JsonWebTokenHandler _handler = new();

    public TokenService(IOptions<JwtOptions> options, IClock clock)
    {
        _options = options.Value;
        _clock = clock;

        // Startup validation has already checked that the key exists and is long enough.
        var key = new SymmetricSecurityKey(_options.GetSigningKeyBytes());
        _signingCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
    }

    public int AccessTokenLifetimeSeconds => _options.AccessTokenMinutes * 60;

    public string CreateAccessToken(User user)
    {
        var now = _clock.UtcNow.UtcDateTime;

        return _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Email, user.Email),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
                // Application permission checked by the can-edit-quotes policy. Every
                // internal user may edit quotes, as in Day 2; the token now says so
                // explicitly, signed by this API.
                new Claim(QuotesClaimTypes.Permission, QuotesPermissions.Edit)
            ]),
            // Set from IClock so tests control the time. Without these the
            // library would use DateTime.UtcNow.
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(_options.AccessTokenMinutes),
            SigningCredentials = _signingCredentials
        });
    }

    public TimeSpan RefreshTokenLifetime => TimeSpan.FromDays(_options.RefreshTokenDays);

    // 32 cryptographically random bytes (256 bits), Base64Url-encoded. Only the
    // hash is stored; the raw token is returned to the client and then forgotten.
    public string CreateRefreshToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    // SHA-256 as 64 uppercase hex characters. A fast hash is enough here, unlike
    // passwords: the token has 256 bits of randomness, so it cannot be guessed.
    public static string HashRefreshToken(string refreshToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken)));
}
