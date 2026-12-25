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
        services.AddJwtOptions(configuration);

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

        // Invalid values (such as "maybe") stop startup instead of the first request.
        services.AddOptions<AuthenticationErrorOptions>()
            .Bind(configuration.GetSection(AuthenticationErrorOptions.SectionName))
            .ValidateOnStart();

        // Configured through options rather than inside AddJwtBearer(...), so the
        // settings are read when the first request needs them. By then all
        // configuration sources have been loaded, including the ones tests add.
        services.AddOptions<JwtBearerOptions>(InternalScheme)
            .Configure<IOptions<JwtOptions>, IClock, IOptions<AuthenticationErrorOptions>, IHostEnvironment>(
                (options, jwtOptions, clock, errorOptions, environment) =>
            {
                var jwt = jwtOptions.Value;

                options.MapInboundClaims = false; // keep "sub" as "sub"
                // error_description in WWW-Authenticate: Development only by default.
                options.IncludeErrorDetails = errorOptions.Value.ShouldIncludeDetails(environment);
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
                    // Marks identities from this scheme, for OwnerResolver.
                    AuthenticationType = InternalScheme
                };

                options.Events = new JwtBearerEvents { OnChallenge = KeepInvalidTokenErrorCode };
            });

        services.AddSingleton<IOwnerResolver, OwnerResolver>();
        services.AddSingleton<IAuthorizationHandler, CanDeleteOwnQuoteHandler>();
        services.AddSingleton<IAuthorizationHandler, CanModifyOwnCollectionHandler>();
        services.AddAuthorizationBuilder()
            // Claim-based. Internal tokens carry the claim from TokenService; Entra
            // tokens get it from EntraPermissionMapper after validation.
            .AddPolicy(AuthorizationPolicies.CanEditQuotes, policy => policy
                .RequireAuthenticatedUser()
                .RequireClaim(QuotesClaimTypes.Permission, QuotesPermissions.Edit))
            // App-only Entra callers with the Quotes.Read role. The authentication type
            // check keeps an internal JWT out even if it somehow carried the claim.
            .AddPolicy(AuthorizationPolicies.CanReadQuotesAsService, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context => context.User.Identities.Any(identity =>
                    identity.AuthenticationType == EntraIdScheme &&
                    identity.HasClaim(QuotesClaimTypes.Permission, QuotesPermissions.ServiceRead))))
            // Custom requirement, evaluated against a loaded Quote (resource-based).
            .AddPolicy(AuthorizationPolicies.CanDeleteOwnQuote, policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new CanDeleteOwnQuoteRequirement()))
            // Custom requirement, evaluated against a loaded Collection (resource-based).
            .AddPolicy(AuthorizationPolicies.CanModifyOwnCollection, policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new CanModifyOwnCollectionRequirement()));

        services.AddSingleton<TokenService>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<RefreshTokenService>();

        return services;
    }

    // Binds the "Jwt" section and validates it when the app starts, so a missing or weak
    // key or an out-of-range lifetime stops startup instead of failing on the first login.
    // Messages name the setting, never its value, so a rejected key is never logged.
    public static OptionsBuilder<JwtOptions> AddJwtOptions(
        this IServiceCollection services,
        IConfiguration configuration) =>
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
            .Validate(options => options.AccessTokenMinutes is > 0 and <= JwtOptions.MaxAccessTokenMinutes,
                $"Jwt:AccessTokenMinutes must be between 1 and {JwtOptions.MaxAccessTokenMinutes}.")
            .Validate(options => options.RefreshTokenDays is > 0 and <= JwtOptions.MaxRefreshTokenDays,
                $"Jwt:RefreshTokenDays must be between 1 and {JwtOptions.MaxRefreshTokenDays}.")
            .ValidateOnStart();

    // With IncludeErrorDetails off, JwtBearer leaves out both error="invalid_token"
    // and error_description. The error code reveals nothing about which check failed,
    // and RFC 6750 (section 3.1) says it should be sent when a token was rejected, so
    // it is put back. Only error_description depends on the setting.
    internal static Task KeepInvalidTokenErrorCode(JwtBearerChallengeContext context)
    {
        if (context.AuthenticateFailure is not null && string.IsNullOrEmpty(context.Error))
            context.Error = "invalid_token";

        return Task.CompletedTask;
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

        var created = await EnsureUserAsync(app, email, password, ct);
        if (created is not null)
            logger.LogInformation("Created development user {UserId}.", created.Id);
    }

    // Controlled test account for a deployed environment. Off unless TestAccount:Enabled is true, so it
    // is not public registration: nobody can create an account through the API, only the operator who
    // sets these values. The password must come from a secret store (for example a Container Apps
    // secret exposed as an environment variable), never from Git. With ephemeral storage the account
    // is created again at each start. It is a normal user: same hashing, same JWT login, same ownership rules.
    public static async Task ProvisionTestAccountAsync(this WebApplication app, CancellationToken ct)
    {
        if (!app.Configuration.GetValue<bool>("TestAccount:Enabled"))
            return;

        var email = app.Configuration["TestAccount:Email"];
        var password = app.Configuration["TestAccount:Password"];
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("TestAccountProvisioning");

        // Fail closed with messages that name the setting, never the value.
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password))
            throw new InvalidOperationException("TestAccount:Enabled is true but TestAccount:Email or TestAccount:Password is missing.");
        if (password.Length < MinTestAccountPasswordLength)
            throw new InvalidOperationException($"TestAccount:Password must be at least {MinTestAccountPasswordLength} characters.");
        if (!PasswordHasher.IsWithinLengthLimit(password))
            throw new InvalidOperationException(
                $"TestAccount:Password must be {PasswordHasher.MaxPasswordBytes} UTF-8 bytes or fewer.");

        var created = await EnsureUserAsync(app, email, password, ct);
        if (created is not null)
            logger.LogInformation("Created test user {UserId}.", created.Id);
    }

    private const int MinTestAccountPasswordLength = 20;

    // Returns the new user, or null when the email already exists (nothing is changed then).
    private static async Task<User?> EnsureUserAsync(WebApplication app, string email, string password, CancellationToken ct)
    {
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();

        if (await users.GetByEmailAsync(User.NormalizeEmail(email), ct) is not null)
            return null;

        var user = new User(email, PasswordHasher.Hash(password));
        await users.AddAsync(user, ct);
        return user;
    }
}
