using System.Globalization;
using System.Security.Claims;
using QuotesApi.Extensions;

namespace QuotesApi.Authorization;

// Works out who owns what the caller creates, and whether the caller owns a quote.
public interface IQuoteOwnerResolver
{
    // The owner key for the authenticated caller, or null when it cannot be derived
    // safely (anonymous, unknown scheme, missing or malformed claims). Never throws.
    string? GetOwnerId(ClaimsPrincipal user);
}

// Owner keys are built only from claims that an authentication handler has already
// validated, never from the request body or route. Each scheme gets its own prefix,
// so identities from different issuers can never produce the same key:
//
//   internal:{userId}           internal JWT: "sub" is Users.Id (a positive integer)
//   entra:{tenantId}:{objectId} Entra ID: "tid" and "oid", both GUIDs, lowercase
//
// Entra "oid" is the object ID of the signed-in user (delegated token) or of the
// client app's service principal (app-only token). Object IDs are unique across a
// tenant's directory, so a user and an app never share a key. "sub" is not used for
// Entra: it differs for the same user in every client app.
public sealed class QuoteOwnerResolver : IQuoteOwnerResolver
{
    public const string InternalPrefix = "internal:";
    public const string EntraPrefix = "entra:";

    public string? GetOwnerId(ClaimsPrincipal user)
    {
        // Exactly one authenticated identity: anything else is ambiguous.
        var identities = user.Identities.Where(identity => identity.IsAuthenticated).ToList();
        if (identities.Count != 1)
            return null;

        var identity = identities[0];

        // AuthenticationType is set by each JwtBearer scheme's validation parameters,
        // so it names the handler that validated these claims.
        return identity.AuthenticationType switch
        {
            AuthenticationExtensions.InternalScheme => InternalOwnerId(identity),
            AuthenticationExtensions.EntraIdScheme => EntraOwnerId(identity),
            _ => null
        };
    }

    private static string? InternalOwnerId(ClaimsIdentity identity)
    {
        // Single "sub" holding a positive integer, written back in canonical form.
        var subjects = identity.FindAll("sub").ToList();
        if (subjects.Count != 1 ||
            !int.TryParse(subjects[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var userId) ||
            userId <= 0)
        {
            return null;
        }

        return InternalPrefix + userId.ToString(CultureInfo.InvariantCulture);
    }

    private static string? EntraOwnerId(ClaimsIdentity identity)
    {
        var tenantId = SingleGuid(identity, EntraClaimTypes.TenantId);
        var objectId = SingleGuid(identity, EntraClaimTypes.ObjectId);

        return tenantId is null || objectId is null
            ? null
            : $"{EntraPrefix}{tenantId.Value:D}:{objectId.Value:D}"; // "D" is lowercase
    }

    private static Guid? SingleGuid(ClaimsIdentity identity, string claimType)
    {
        var claims = identity.FindAll(claimType).ToList();
        return claims.Count == 1 && Guid.TryParseExact(claims[0].Value, "D", out var value) && value != Guid.Empty
            ? value
            : null;
    }
}
