using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;

namespace QuotesApi.Extensions;

public static class AuthenticationExtensions
{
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

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer();

        // Configured through options rather than inside AddJwtBearer(...), so the
        // settings are read when the first request needs them. By then all
        // configuration sources have been loaded, including the ones tests add.
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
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
                        JwtLifetimeValidator.Validate(notBefore, expires, parameters, clock)
                };
            });

        services.AddAuthorization();

        services.AddSingleton<TokenService>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<RefreshTokenService>();

        return services;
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
