using System.Security.Claims;
using KeyGate.Access.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace KeyGate.Access.Endpoints;

internal static class AccessEndpoints
{
    public const string ApiKeyHeader = "X-Api-Key";

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder app)
    {
        // Management: the caller must be authenticated as a developer.
        var clients = app.MapGroup("/clients")
            .RequireAuthorization()
            .AddEndpointFilter<DatabaseUnavailableFilter>();

        clients.MapPost("/", RegisterClientAsync);
        clients.MapPost("/{clientId:guid}/keys", CreateKeyAsync);
        clients.MapDelete("/{clientId:guid}/keys/{keyId:guid}", RevokeKeyAsync);

        // Validation: the API key itself is the credential, so no developer login is needed.
        app.MapPost("/keys/validate", ValidateKeyAsync)
            .AllowAnonymous()
            .AddEndpointFilter<DatabaseUnavailableFilter>();

        return app;
    }

    private static async Task<IResult> RegisterClientAsync(
        RegisterClientRequest? request,
        ClaimsPrincipal user,
        ApiKeyService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetDeveloperId(user, out var developerId))
        {
            return Results.Unauthorized();
        }

        var result = await service.RegisterClientAsync(developerId, request?.Name, cancellationToken);
        if (!result.Succeeded)
        {
            return ToProblem(result.Failure!.Value);
        }

        var client = result.Value!;
        return Results.Created($"/clients/{client.Id}", new ClientResponse(client.Id, client.Name, client.Version));
    }

    private static async Task<IResult> CreateKeyAsync(
        Guid clientId,
        CreateKeyRequest? request,
        ClaimsPrincipal user,
        ApiKeyService service,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        if (!TryGetDeveloperId(user, out var developerId))
        {
            return Results.Unauthorized();
        }

        var result = await service.CreateKeyAsync(developerId, clientId, request?.ExpiresAtUtc, cancellationToken);
        if (!result.Succeeded)
        {
            return ToProblem(result.Failure!.Value);
        }

        // The response carries the only copy of the raw key, so it must not be stored by caches.
        http.Response.Headers.CacheControl = "no-store";
        var issued = result.Value!;
        return Results.Json(
            new KeyCreatedResponse(issued.KeyId, issued.RawKey, issued.ExpiresAtUtc),
            statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> RevokeKeyAsync(
        Guid clientId,
        Guid keyId,
        ClaimsPrincipal user,
        ApiKeyService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetDeveloperId(user, out var developerId))
        {
            return Results.Unauthorized();
        }

        var failure = await service.RevokeKeyAsync(developerId, clientId, keyId, cancellationToken);
        return failure is null ? Results.NoContent() : ToProblem(failure.Value);
    }

    private static async Task<IResult> ValidateKeyAsync(
        HttpContext http,
        ApiKeyService service,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";

        var validated = await service.ValidateKeyAsync(http.Request.Headers[ApiKeyHeader].ToString(), cancellationToken);

        // One answer for unknown, expired and revoked keys, so the response reveals nothing.
        return validated is null
            ? Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "The API key is not valid.")
            : Results.Ok(new KeyValidatedResponse(validated.ClientId, validated.KeyId, validated.ExpiresAtUtc));
    }

    // The developer id is read only from the authenticated principal. A principal without a
    // usable id is treated as not authenticated.
    private static bool TryGetDeveloperId(ClaimsPrincipal user, out Guid developerId) =>
        Guid.TryParse(user.FindFirstValue(AccessModule.DeveloperIdClaim), out developerId)
        && developerId != Guid.Empty;

    private static IResult ToProblem(AccessFailure failure) => failure switch
    {
        AccessFailure.NotFound => Results.Problem(
            statusCode: StatusCodes.Status404NotFound, title: "The client or key was not found."),
        AccessFailure.KeyLimitReached => Results.Problem(
            statusCode: StatusCodes.Status409Conflict, title: "The client already has the maximum number of active API keys."),
        AccessFailure.ConcurrencyConflict => Results.Problem(
            statusCode: StatusCodes.Status409Conflict, title: "The client was changed by another request. Reload and try again."),
        AccessFailure.InvalidInput => Results.Problem(
            statusCode: StatusCodes.Status400BadRequest, title: "The request is not valid."),
        _ => throw new ArgumentOutOfRangeException(nameof(failure), failure, "Unmapped access failure."),
    };
}
