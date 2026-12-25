using System.Security.Claims;
using QuotesApi.Services;

namespace QuotesApi.Authorization;

// Turns Entra's permission claims into this API's own permission claim, so the
// can-edit-quotes policy can be a plain claim check for both schemes.
//
// Normalization is needed because:
// - "scp" is ONE space-separated string ("openid Quotes.Write"), so a plain
//   RequireClaim("scp", "Quotes.Write") would never match it;
// - delegated tokens are judged by "scp" only and app-only tokens by "roles" only
//   (a role assigned to a user must not replace the scope the user consented to).
//
// Called only from OnTokenValidated, i.e. after signature, issuer, audience,
// lifetime, tenant, version, client allow-list and permission-presence checks.
public static class EntraPermissionMapper
{
    public static void ApplyTrustedPermissions(ClaimsIdentity identity, EntraIdOptions options)
    {
        // A token could contain a claim that happens to be called "permission"
        // (for example through optional or custom claims in Entra). Only this API
        // decides what that claim means, so any such claim is removed first.
        foreach (var external in identity.FindAll(QuotesClaimTypes.Permission).ToList())
            identity.RemoveClaim(external);

        if (GrantsServiceRead(identity, options))
        {
            identity.AddClaim(new Claim(
                QuotesClaimTypes.Permission, QuotesPermissions.ServiceRead, ClaimValueTypes.String, issuer: "QuotesApi"));
        }

        if (GrantsEdit(identity, options))
        {
            identity.AddClaim(new Claim(
                QuotesClaimTypes.Permission, QuotesPermissions.Edit, ClaimValueTypes.String, issuer: "QuotesApi"));
        }
    }

    // App-only tokens only: a delegated token (with "scp") never gets the service-read permission.
    public static bool GrantsServiceRead(ClaimsIdentity identity, EntraIdOptions options) =>
        !identity.FindAll(EntraClaimTypes.Scope).Any() &&
        identity.FindAll(EntraClaimTypes.Roles)
            .Any(claim => string.Equals(claim.Value, options.ReadAppRole, StringComparison.Ordinal));

    public static bool GrantsEdit(ClaimsIdentity identity, EntraIdOptions options)
    {
        var scopeClaims = identity.FindAll(EntraClaimTypes.Scope).ToList();

        // Delegated token (a user signed in): only the scopes count. Exact,
        // case-sensitive match after splitting on spaces.
        if (scopeClaims.Count > 0)
        {
            return scopeClaims
                .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Contains(options.RequiredScope, StringComparer.Ordinal);
        }

        // App-only token (no user): only the application roles count.
        return identity.FindAll(EntraClaimTypes.Roles)
            .Any(claim => string.Equals(claim.Value, options.RequiredAppRole, StringComparison.Ordinal));
    }
}
