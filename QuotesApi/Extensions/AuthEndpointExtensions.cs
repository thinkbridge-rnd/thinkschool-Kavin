using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;

namespace QuotesApi.Extensions;

public static class AuthEndpointExtensions
{
    public static WebApplication MapAuthEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/auth");

        group.MapPost("/login", async (
            LoginRequest request,
            IUserRepository users,
            TokenService tokens,
            RefreshTokenService refreshTokens,
            CancellationToken ct) =>
        {
            // These checks do not depend on any account, so they reveal nothing about which emails exist.
            var errors = new Dictionary<string, string[]>();
            if (string.IsNullOrWhiteSpace(request.Email))
                errors["email"] = ["Email is required."];
            if (string.IsNullOrEmpty(request.Password))
                errors["password"] = ["Password is required."];
            else if (!PasswordHasher.IsWithinLengthLimit(request.Password))
                errors["password"] = [$"Password must be {PasswordHasher.MaxPasswordBytes} UTF-8 bytes or fewer."];

            if (errors.Count > 0)
                return Results.ValidationProblem(errors);

            var email = User.NormalizeEmail(request.Email!);
            var password = request.Password!;
            var user = await users.GetByEmailAsync(email, ct);

            if (user is null)
            {
                // Spend the same BCrypt time as a real check, then give the same answer as a wrong password.
                PasswordHasher.VerifyAgainstDummyHash(password);
                return InvalidCredentials();
            }

            if (!PasswordHasher.Verify(password, user.PasswordHash))
                return InvalidCredentials();

            // Each login starts a new token family, so every device has its own session.
            var refreshToken = await refreshTokens.IssueAsync(user, ct);

            return Results.Ok(new LoginResponse(
                tokens.CreateAccessToken(user),
                refreshToken,
                tokens.AccessTokenLifetimeSeconds));
        })
        .AllowAnonymous();

        // The refresh token is the credential, so no access token is needed. An
        // expired access token is the normal reason to call this.
        group.MapPost("/refresh", async (
            RefreshTokenRequest request,
            RefreshTokenService refreshTokens,
            TokenService tokens,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.RefreshToken))
                return MissingRefreshToken();

            // Rotates on success. Unknown, expired, revoked and reused tokens all
            // return null; a reused token has also had its whole family revoked.
            var rotation = await refreshTokens.RotateAsync(request.RefreshToken, ct);
            if (rotation is null)
                return InvalidRefreshToken();

            return Results.Ok(new LoginResponse(
                tokens.CreateAccessToken(rotation.User),
                rotation.RefreshToken,
                tokens.AccessTokenLifetimeSeconds));
        })
        .AllowAnonymous();

        // Always 204 for a well-formed request, so logout can be repeated and does
        // not reveal whether a token exists. Access tokens already issued stay valid
        // until they expire.
        group.MapPost("/logout", async (
            RefreshTokenRequest request,
            RefreshTokenService refreshTokens,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.RefreshToken))
                return MissingRefreshToken();

            await refreshTokens.RevokeAsync(request.RefreshToken, ct);
            return Results.NoContent();
        })
        .AllowAnonymous();

        return app;
    }

    private static IResult MissingRefreshToken() => Results.ValidationProblem(
        new Dictionary<string, string[]> { ["refresh_token"] = ["Refresh token is required."] });

    // One answer for every refresh failure, so a caller cannot tell the reasons apart.
    private static IResult InvalidRefreshToken() => Results.Problem(
        statusCode: StatusCodes.Status401Unauthorized,
        title: "Unauthorized",
        detail: "Invalid refresh token.");

    // Unknown email and wrong password both return this, so a caller cannot tell them apart.
    private static IResult InvalidCredentials() => Results.Problem(
        statusCode: StatusCodes.Status401Unauthorized,
        title: "Unauthorized",
        detail: "Invalid email or password.");
}
