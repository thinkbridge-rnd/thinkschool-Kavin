using Microsoft.Extensions.Primitives;
using Microsoft.IdentityModel.JsonWebTokens;

namespace QuotesApi.Services;

// Reads the "iss" claim of a bearer token WITHOUT checking its signature. The result
// is only used to choose which authentication handler validates the token; it must
// never be used to make a security decision. A forged "iss" just sends the token to
// a handler that then rejects it.
public static class UnvalidatedJwtReader
{
    private static readonly JsonWebTokenHandler Handler = new();

    // Reads the same header value the JwtBearer handler reads (all values joined),
    // so routing and validation always see the same token.
    public static string? GetBearerToken(StringValues authorizationHeader)
    {
        var value = authorizationHeader.ToString();
        const string prefix = "Bearer ";

        if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;

        var token = value[prefix.Length..].Trim();
        return token.Length == 0 ? null : token;
    }

    // Returns false for anything that is not a readable signed JWT. Never throws:
    // routing runs before any handler, so an exception here would be a 500
    // instead of a 401.
    public static bool TryReadIssuer(string? token, out string? issuer)
    {
        issuer = null;

        // Checks the size limit and the header.payload.signature shape first.
        if (string.IsNullOrEmpty(token) || !Handler.CanReadToken(token))
            return false;

        try
        {
            var jwt = new JsonWebToken(token);

            // An encrypted token (JWE) has no readable claims here.
            if (jwt.IsEncrypted)
                return false;

            var value = jwt.Issuer;
            if (string.IsNullOrEmpty(value))
                return false;

            issuer = value;
            return true;
        }
        catch (Exception)
        {
            // Bad Base64, bad JSON, or a claim of the wrong type. The library throws
            // several unrelated exception types for these, so all are caught: the
            // token is simply not routed to Entra, and the internal handler returns
            // 401 for it.
            issuer = null;
            return false;
        }
    }
}
