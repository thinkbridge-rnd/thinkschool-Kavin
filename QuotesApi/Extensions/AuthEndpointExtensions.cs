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

            return Results.Ok(new LoginResponse(
                tokens.CreateAccessToken(user),
                tokens.CreateRefreshToken(),
                tokens.AccessTokenLifetimeSeconds));
        })
        .AllowAnonymous();

        return app;
    }

    // Unknown email and wrong password both return this, so a caller cannot tell them apart.
    private static IResult InvalidCredentials() => Results.Problem(
        statusCode: StatusCodes.Status401Unauthorized,
        title: "Unauthorized",
        detail: "Invalid email or password.");
}
