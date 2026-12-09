using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Authorization;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;

namespace QuotesApi.Extensions;

public static class AuthenticationExtensions
{
    // The Day 2 scheme keeps its original name ("Bearer").
    public const string InternalScheme = JwtBearerDefaults.AuthenticationScheme;
    public const string EntraIdScheme = "EntraId";

    // The default scheme. It does not validate anything itself: it forwards each
    // request to InternalScheme or EntraIdScheme.
    public const string SelectorScheme = "InternalOrEntraId";

    public static IServiceCollection AddJwtAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Checked when the app starts, so a missing or weak key stops startup
        // instead of failing on the first login.
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .Validate(options => !string.IsNullOrWhiteSpace(options.SigningKey),
                "Jwt:SigningKey is missing. Set it with User Secrets or the Jwt__SigningKey environment variable.")
            .Validate(options => string.IsNullOrWhiteSpace(options.SigningKey) || options.GetSigningKeyBytes() is not null,
                "Jwt:SigningKey must be Base64-encoded.")
            .Validate(options => options.GetSigningKeyBytes() is not { Length: < JwtOptions.MinimumSigningKeyBytes },
                $"Jwt:SigningKey must decode to at least {JwtOptions.MinimumSigningKeyBytes} bytes (256 bits).")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Issuer), "Jwt:Issuer is required.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Audience), "Jwt:Audience is required.")
            .Validate(options => options.AccessTokenMinutes > 0, "Jwt:AccessTokenMinutes must be greater than 0.")
            .Validate(options => options.RefreshTokenDays > 0, "Jwt:RefreshTokenDays must be greater than 0.")
            .ValidateOnStart();

        services.AddAuthentication(SelectorScheme)
            .AddJwtBearer(InternalScheme)
            .AddJwtBearer(EntraIdScheme)
            .AddPolicyScheme(SelectorScheme, "Internal or Entra ID JWT", options =>
            {
                // Used for every operation (authenticate, challenge, forbid), so a
                // rejected Entra token gets the Entra handler's WWW-Authenticate error.
                options.ForwardDefaultSelector = SelectScheme;
            });

        services.AddEntraIdAuthentication(configuration);

        // Configured through options rather than inside AddJwtBearer(...), so the
        // settings are read when the first request needs them. By then all
        // configuration sources have been loaded, including the ones tests add.
        services.AddOptions<JwtBearerOptions>(InternalScheme)
            .Configure<IOptions<JwtOptions>, IClock>((options, jwtOptions, clock) =>
            {
                var jwt = jwtOptions.Value;

                options.MapInboundClaims = false; // keep "sub" as "sub"
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwt.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwt.Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(jwt.GetSigningKeyBytes()),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    RequireSignedTokens = true,
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    // One process issues and validates tokens with one clock, so no
                    // allowance for clock differences is needed. The default is 5 minutes.
                    ClockSkew = TimeSpan.Zero,
                    // Same checks as the built-in lifetime validator, using IClock.
                    // See JwtLifetimeValidator for why this is needed.
                    LifetimeValidator = (notBefore, expires, _, parameters) =>
                        JwtLifetimeValidator.Validate(notBefore, expires, parameters, clock),
                    // Marks identities from this scheme, for QuotesWriteAuthorizationHandler.
                    AuthenticationType = InternalScheme
                };
            });

        services.AddSingleton<IAuthorizationHandler, QuotesWriteAuthorizationHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(AuthorizationPolicies.QuotesWrite, policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new QuotesWriteRequirement()));

        services.AddSingleton<TokenService>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<RefreshTokenService>();

        return services;
    }

    // Picks the handler for one request. Only an Entra token for the configured
    // tenant goes to the Entra handler. Everything else, including no token, a
    // malformed token or an unknown issuer, goes to the internal handler, which
    // behaves exactly as it did before Entra ID was added.
    private static string SelectScheme(HttpContext context)
    {
        var entra = context.RequestServices.GetRequiredService<IOptions<EntraIdOptions>>().Value;
        if (!entra.Enabled)
            return InternalScheme;

        var token = UnvalidatedJwtReader.GetBearerToken(context.Request.Headers.Authorization);

        // Exact, case-sensitive match, like the issuer check the handler then does.
        return UnvalidatedJwtReader.TryReadIssuer(token, out var issuer) &&
               string.Equals(issuer, entra.Issuer, StringComparison.Ordinal)
            ? EntraIdScheme
            : InternalScheme;
    }

    // Development only: creates one user from User Secrets (SeedUser:Email and
    // SeedUser:Password) if that user does not exist yet. No credentials are
    // stored in the repository.
    public static async Task SeedDevelopmentUserAsync(this WebApplication app, CancellationToken ct)
    {
        if (!app.Environment.IsDevelopment())
            return;

        var email = app.Configuration["SeedUser:Email"];
        var password = app.Configuration["SeedUser:Password"];
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DevelopmentUserSeed");

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password))
        {
            logger.LogInformation("No development user configured. Set SeedUser:Email and SeedUser:Password with User Secrets.");
            return;
        }

        if (!PasswordHasher.IsWithinLengthLimit(password))
            throw new InvalidOperationException(
                $"SeedUser:Password must be {PasswordHasher.MaxPasswordBytes} UTF-8 bytes or fewer.");

        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();

        if (await users.GetByEmailAsync(User.NormalizeEmail(email), ct) is not null)
            return;

        var user = new User(email, PasswordHasher.Hash(password));
        await users.AddAsync(user, ct);
        logger.LogInformation("Created development user {UserId}.", user.Id);
    }
}
