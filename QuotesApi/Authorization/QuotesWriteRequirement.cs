using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using QuotesApi.Extensions;
using QuotesApi.Services;

namespace QuotesApi.Authorization;

public static class AuthorizationPolicies
{
    // Creating and deleting quotes.
    public const string QuotesWrite = "QuotesWrite";
}

public sealed class QuotesWriteRequirement : IAuthorizationRequirement;

// Decides who may write quotes, based on which handler authenticated the caller.
//
// - Internal token: issued by this API after a password login. Being signed in is
//   enough, exactly as in Day 2.
// - Entra token with "scp": a delegated token (a user signed in through an app).
//   It must contain the required scope. App roles in it are ignored, so a role
//   assigned to the user does not replace the consent the scope represents.
// - Entra token without "scp": an application token (no user). It must contain
//   the required app role in "roles".
public sealed class QuotesWriteAuthorizationHandler : AuthorizationHandler<QuotesWriteRequirement>
{
    public const string ScopeClaim = "scp";
    public const string RolesClaim = "roles";

    private readonly IOptions<EntraIdOptions> _entraOptions;

    public QuotesWriteAuthorizationHandler(IOptions<EntraIdOptions> entraOptions) =>
        _entraOptions = entraOptions;

    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context, QuotesWriteRequirement requirement)
    {
        // AuthenticationType is set by each JwtBearer scheme's token validation
        // parameters, so it says which handler validated this identity.
        foreach (var identity in context.User.Identities.Where(identity => identity.IsAuthenticated))
        {
            if (identity.AuthenticationType == AuthenticationExtensions.InternalScheme ||
                (identity.AuthenticationType == AuthenticationExtensions.EntraIdScheme && HasEntraPermission(identity)))
            {
                context.Succeed(requirement);
                break;
            }
        }

        // Not calling Succeed means 403 for a signed-in caller (401 if not signed in).
        return Task.CompletedTask;
    }

    private bool HasEntraPermission(ClaimsIdentity identity)
    {
        var options = _entraOptions.Value;
        if (!options.Enabled)
            return false;

        var scopeClaims = identity.FindAll(ScopeClaim).ToList();
        if (scopeClaims.Count > 0)
        {
            // "scp" is one space-separated string. Compared exactly: "Quotes.Write.All"
            // or "quotes.write" do not count as "Quotes.Write".
            return scopeClaims
                .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Contains(options.RequiredScope, StringComparer.Ordinal);
        }

        // "roles" is a JSON array; each entry becomes its own claim.
        return identity.FindAll(RolesClaim)
            .Any(claim => string.Equals(claim.Value, options.RequiredAppRole, StringComparison.Ordinal));
    }
}
