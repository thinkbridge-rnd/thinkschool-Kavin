using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Services;

namespace QuotesApi.Extensions;

public static class EntraIdAuthenticationExtensions
{
    public const string TenantIdClaim = "tid";
    public const string VersionClaim = "ver";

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
            .Validate(o => !o.Enabled || o.ClockSkewSeconds is >= 0 and <= 300,
                "EntraId:ClockSkewSeconds must be between 0 and 300.")
            .ValidateOnStart();

        services.AddOptions<JwtBearerOptions>(AuthenticationExtensions.EntraIdScheme)
            .Configure<IOptions<EntraIdOptions>, IClock>((options, entraOptions, clock) =>
            {
                var entra = entraOptions.Value;

                options.MapInboundClaims = false; // keep "scp", "roles", "tid" as they are

                // When disabled, no authority is set and the scheme is never selected.
                if (!entra.Enabled)
                    return;

                // The handler downloads
                //   {Authority}/.well-known/openid-configuration
                // and from it Entra's public signing keys (JWKS). Keys are cached and
                // refreshed automatically when Entra rotates them. Only https is allowed.
                options.Authority = entra.Authority;
                options.RequireHttpsMetadata = true;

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

                    // Marks identities from this scheme, for QuotesWriteAuthorizationHandler.
                    AuthenticationType = AuthenticationExtensions.EntraIdScheme,
                    NameClaimType = "name",
                    RoleClaimType = "roles"
                };

                // Extra checks after signature, issuer, audience and lifetime pass.
                options.Events = new JwtBearerEvents
                {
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
                            context.Fail("Only Entra ID v2.0 access tokens are accepted.");

                        return Task.CompletedTask;
                    }
                };
            });

        return services;
    }
}
