using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Authorization;
using QuotesApi.Services;

namespace QuotesApi.Extensions;

public static class EntraIdAuthenticationExtensions
{
    public const string TenantIdClaim = EntraClaimTypes.TenantId;
    public const string VersionClaim = EntraClaimTypes.Version;
    public const string AuthorizedPartyClaim = EntraClaimTypes.AuthorizedParty;

    // Options and token validation for the "EntraId" JwtBearer scheme, which
    // AddJwtAuthentication registers.
    internal static IServiceCollection AddEntraIdAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Checked only when Enabled is true, so the API still starts with internal
        // JWTs alone when no Entra tenant is configured.
        services.AddOptions<EntraIdOptions>()
            .Bind(configuration.GetSection(EntraIdOptions.SectionName))
            .Validate(o => !o.Enabled || EntraIdOptions.IsGuid(o.TenantId),
                "EntraId:TenantId must be a tenant ID (GUID) when EntraId:Enabled is true. " +
                "Set it with User Secrets or the EntraId__TenantId environment variable.")
            .Validate(o => !o.Enabled || EntraIdOptions.IsGuid(o.ClientId),
                "EntraId:ClientId must be the API app registration's client ID (GUID) when EntraId:Enabled is true. " +
                "Set it with User Secrets or the EntraId__ClientId environment variable.")
            .Validate(o => !o.Enabled || EntraIdOptions.IsHttpsUrl(o.Instance),
                "EntraId:Instance must be an absolute https URL, such as https://login.microsoftonline.com/.")
            .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.EffectiveAudience),
                "EntraId:Audience must not be blank when EntraId:Enabled is true.")
            .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.RequiredScope),
                "EntraId:RequiredScope is required when EntraId:Enabled is true.")
            .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.RequiredAppRole),
                "EntraId:RequiredAppRole is required when EntraId:Enabled is true.")
            .Validate(o => !o.Enabled || !string.IsNullOrWhiteSpace(o.ReadAppRole),
                "EntraId:ReadAppRole is required when EntraId:Enabled is true.")
            .Validate(o => !o.Enabled || !string.Equals(o.ReadAppRole, o.RequiredAppRole, StringComparison.Ordinal),
                "EntraId:ReadAppRole must differ from EntraId:RequiredAppRole, or a reader would gain edit access.")
            // Fail closed: when enabled, at least one client app must be listed.
            .Validate(o => !o.Enabled || o.AllowedClientIds.Count > 0,
                "EntraId:AllowedClientIds must list at least one client app ID when EntraId:Enabled is true. " +
                "Set it with User Secrets (EntraId:AllowedClientIds:0) or the EntraId__AllowedClientIds__0 environment variable.")
            .Validate(o => !o.Enabled || o.AllowedClientIds.All(EntraIdOptions.IsGuid),
                "Every EntraId:AllowedClientIds entry must be a client ID (GUID).")
            .Validate(o => !o.Enabled || o.ClockSkewSeconds is >= 0 and <= 300,
                "EntraId:ClockSkewSeconds must be between 0 and 300.")
            .ValidateOnStart();

        // Entra metadata and JWKS downloads go through this named client's resilience pipeline.
        services.AddEntraMetadataHttpClient();

        services.AddOptions<JwtBearerOptions>(AuthenticationExtensions.EntraIdScheme)
            .Configure<IOptions<EntraIdOptions>, IClock, IOptions<AuthenticationErrorOptions>, IHostEnvironment, IServiceProvider>(
                (options, entraOptions, clock, errorOptions, environment, provider) =>
            {
                var entra = entraOptions.Value;

                options.MapInboundClaims = false; // keep "scp", "roles", "tid", "azp" as they are
                // error_description in WWW-Authenticate: Development only by default.
                options.IncludeErrorDetails = errorOptions.Value.ShouldIncludeDetails(environment);

                // When disabled, no authority is set and the scheme is never selected.
                if (!entra.Enabled)
                    return;

                // The handler downloads
                //   {Authority}/.well-known/openid-configuration
                // and from it Entra's public signing keys (JWKS). Keys are cached and
                // refreshed automatically when Entra rotates them. Only https is allowed.
                options.Authority = entra.Authority;
                options.RequireHttpsMetadata = true;

                // Metadata and JWKS requests take the retry, circuit-breaker and timeout
                // pipeline of the "entra-metadata" client (see EntraMetadataHttpClient).
                options.BackchannelHttpHandler = EntraMetadataHttpClient.CreateBackchannelHandler(provider);

                options.TokenValidationParameters = new TokenValidationParameters
                {
                    // Only v2 tokens from this one tenant.
                    ValidateIssuer = true,
                    ValidIssuer = entra.Issuer,

                    // Only tokens issued for this API. This rejects ID tokens and
                    // tokens for other APIs (such as Microsoft Graph) from the same tenant.
                    ValidateAudience = true,
                    ValidAudience = entra.EffectiveAudience,
                    // Exact match: by default the library would also accept "{aud}/".
                    IgnoreTrailingSlashWhenValidatingAudience = false,

                    // Signed by Entra with one of the keys from its JWKS, using RS256.
                    // Pinning the algorithm stops HS256 tokens ("algorithm confusion")
                    // and unsigned "alg":"none" tokens.
                    ValidateIssuerSigningKey = true,
                    RequireSignedTokens = true,
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],

                    // exp is required; nbf/exp are checked against IClock, like the
                    // internal scheme, with a small allowance for clock differences
                    // between Entra and this server.
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    ClockSkew = TimeSpan.FromSeconds(entra.ClockSkewSeconds),
                    LifetimeValidator = (notBefore, expires, _, parameters) =>
                        JwtLifetimeValidator.Validate(notBefore, expires, parameters, clock),

                    // Marks identities from this scheme, for OwnerResolver.
                    AuthenticationType = AuthenticationExtensions.EntraIdScheme,
                    NameClaimType = "name",
                    RoleClaimType = "roles"
                };

                // Parsed once; startup validation has checked that every entry is a GUID.
                var allowedClients = entra.AllowedClientIds.Select(Guid.Parse).ToHashSet();

                // Extra checks after signature, issuer, audience and lifetime pass.
                // Each failure is a 401: the token is genuine, but it is not an
                // acceptable credential for this API, so no identity is created.
                options.Events = new JwtBearerEvents
                {
                    OnChallenge = async context =>
                    {
                        await AuthenticationExtensions.KeepInvalidTokenErrorCode(context);

                        // JwtBearer writes error_description only for the library's own
                        // exception types. Failures from OnTokenValidated below (tenant,
                        // version, client app, permissions) would get none, so their
                        // message is used, but only where details are enabled.
                        if (context.Options.IncludeErrorDetails &&
                            context.AuthenticateFailure is AuthenticationFailureException failure &&
                            string.IsNullOrEmpty(context.ErrorDescription))
                        {
                            context.ErrorDescription = failure.Message;
                        }
                    },
                    OnTokenValidated = context =>
                    {
                        var principal = context.Principal!;

                        // The issuer already names the tenant; "tid" must agree.
                        if (!string.Equals(principal.FindFirst(TenantIdClaim)?.Value, entra.TenantId,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            context.Fail("The token's tenant is not the configured tenant.");
                            return Task.CompletedTask;
                        }

                        // A v2 access token says so in "ver".
                        if (principal.FindFirst(VersionClaim)?.Value != "2.0")
                        {
                            context.Fail("Only Entra ID v2.0 access tokens are accepted.");
                            return Task.CompletedTask;
                        }

                        // Only approved client apps. "azp" is the client ID of the app
                        // that obtained the token, in delegated and app-only tokens alike.
                        // Compared as GUIDs, so letter case does not matter.
                        if (!Guid.TryParse(principal.FindFirst(AuthorizedPartyClaim)?.Value, out var clientId) ||
                            !allowedClients.Contains(clientId))
                        {
                            context.Fail("The token was issued to a client application that is not allowed.");
                            return Task.CompletedTask;
                        }

                        // A token must carry at least one permission: a non-empty "scp"
                        // (delegated) or "roles" (application). Which permission an
                        // endpoint needs is decided later, by authorization (403).
                        if (!HasAnyPermission(principal))
                        {
                            context.Fail("The token carries no delegated scopes or application roles.");
                            return Task.CompletedTask;
                        }

                        // Quote ownership is keyed on the object ID ("oid") of the user
                        // or app. v2 access tokens normally contain it, but this is not
                        // assumed: without exactly one GUID "oid" the token is rejected.
                        var objectIds = principal.FindAll(EntraClaimTypes.ObjectId).ToList();
                        if (objectIds.Count != 1 || !Guid.TryParseExact(objectIds[0].Value, "D", out var objectId) ||
                            objectId == Guid.Empty)
                        {
                            context.Fail("The token has no valid object ID (oid).");
                            return Task.CompletedTask;
                        }

                        // Every check passed: only now derive this API's permission
                        // claim from "scp" / "roles" (removing any supplied by the token).
                        EntraPermissionMapper.ApplyTrustedPermissions((ClaimsIdentity)principal.Identity!, entra);

                        return Task.CompletedTask;
                    }
                };
            });

        return services;
    }

    private static bool HasAnyPermission(ClaimsPrincipal principal) =>
        principal.FindAll(EntraClaimTypes.Scope)
            .Concat(principal.FindAll(EntraClaimTypes.Roles))
            .Any(claim => !string.IsNullOrWhiteSpace(claim.Value));
}
