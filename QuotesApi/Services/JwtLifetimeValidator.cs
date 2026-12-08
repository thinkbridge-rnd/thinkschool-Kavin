using Microsoft.IdentityModel.Tokens;

namespace QuotesApi.Services;

// Lifetime checks use IClock and treat expiration as an exclusive boundary.
//
// Why this is needed: the built-in check always uses the real system clock.
// TokenValidationParameters.TimeProvider exists in IdentityModel 8.19.2 but is
// internal, and JwtBearerOptions.TimeProvider does not reach the lifetime check.
// Without this class, tokens issued with the test clock would look expired, and
// the expiry tests would have to wait 15 real minutes.
//
// It throws the same exception types as the built-in check, so JwtBearer still
// sends the standard WWW-Authenticate error descriptions.
public static class JwtLifetimeValidator
{
    public static bool Validate(
        DateTime? notBefore,
        DateTime? expires,
        TokenValidationParameters parameters,
        IClock clock)
    {
        // 1. A token must have an expiry time.
        if (expires is null)
            throw new SecurityTokenNoExpirationException("The token has no expiration time.");

        // 2. The token cannot become valid after it expires.
        if (notBefore is not null && notBefore.Value > expires.Value)
            throw new SecurityTokenInvalidLifetimeException("The token's not-before time is after its expiry time.")
            {
                NotBefore = notBefore.Value,
                Expires = expires.Value
            };

        var now = clock.UtcNow.UtcDateTime;

        // 3. The token is not valid yet.
        if (notBefore is not null && notBefore.Value > now + parameters.ClockSkew)
            throw new SecurityTokenNotYetValidException("The token is not valid yet.")
            {
                NotBefore = notBefore.Value
            };

        // 4. A token must not be accepted at or after its expiry.
        if (expires.Value <= now - parameters.ClockSkew)
            throw new SecurityTokenExpiredException("The token has expired.")
            {
                Expires = expires.Value
            };

        return true;
    }
}
