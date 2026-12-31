using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using QuotesApi.Authorization;
using QuotesApi.Caching;
using QuotesApi.Features.Quotes;
using QuotesApi.Middleware;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;

namespace QuotesApi.Extensions;

public static class QuoteEndpointExtensions
{
    public static WebApplication MapQuoteEndpoints(
        this WebApplication app)
    {
        var group = app.MapGroup("/api/quotes");

        // GET all quotes with pagination
        group.MapGet("/", ListCachedQuotesAsync)
        .MarkDatabaseRetrySafe(); // read only

        // GET read model for the quote summary screen. Query path: MediatR query, no domain
        // entities. "summaries" is not an int, so it cannot clash with /{id:int}.
        group.MapGet("/summaries", async (
            ISender sender,
            int? page,
            int? size,
            CancellationToken ct) =>
        {
            var requestedPage = page ?? 1;
            var requestedSize = size ?? 10;

            if (!IsValidPagination(requestedPage, requestedSize))
                return InvalidPagination();

            return Results.Ok(await sender.Send(new GetQuoteSummariesQuery(requestedPage, requestedSize), ct));
        }); // Not marked retry-safe: that allowlist is a reviewed contract (DatabaseFailureHandlingTests).

        // GET quote by ID
        group.MapGet("/{id:int}", GetQuoteAsync)
        .MarkDatabaseRetrySafe(); // read only

        // POST create a quote. Policy can-edit-quotes; the caller becomes the owner.
        group.MapPost("/", async (
            CreateQuoteRequest request,
            ClaimsPrincipal user,
            IOwnerResolver owners,
            ISender sender,
            CancellationToken ct) =>
        {
            // The owner comes from validated claims only. The request body has no
            // owner field; anything extra in the JSON is ignored.
            var ownerId = owners.GetOwnerId(user);
            if (ownerId is null)
                return Results.Forbid();

            // Command path: the handler delegates to QuoteCreationService.
            var result = await sender.Send(new CreateQuoteCommand(request.Author, request.Text, ownerId), ct);

            if (!result.IsSuccess)
            {
                // Same ValidationProblem shape as before: { "author": [...], "text": [...] }
                var errors = result.Errors
                    .GroupBy(error => error.Field)
                    .ToDictionary(
                        group => group.Key,
                        group => group.Select(error => error.Message).ToArray());

                return Results.ValidationProblem(errors);
            }

            var quote = result.Value;

            return Results.Created(
                $"/api/quotes/{quote.Id}", QuoteResponse.From(quote));
        })
        .RequireAuthorization(AuthorizationPolicies.CanEditQuotes)
        .MarkDatabaseRetrySafe(); // one transaction (quote + outbox row when messaging is on); a failure rolls both back, and the relay publishes later, never in the request

        // DELETE quote by ID. Two named policies, checked in this order:
        //   1. can-edit-quotes (endpoint metadata): no token → 401, no permission → 403
        //   2. can-delete-own-quote (resource-based, once the quote is loaded): not the owner → 403
        // A missing or already deleted quote is 404 for any caller who passed step 1.
        group.MapDelete("/{id:int}", async (
            int id,
            ClaimsPrincipal user,
            IAuthorizationService authorization,
            IQuoteRepository repository,
            CancellationToken ct) =>
        {
            var quote = await repository.GetByIdAsync(id, ct);
            if (quote is null)
                return Results.NotFound();

            var ownership = await authorization.AuthorizeAsync(user, quote, AuthorizationPolicies.CanDeleteOwnQuote);
            if (!ownership.Succeeded)
                return Results.Forbid(); // nothing has been written

            // The owner of a quote never changes, so the check above still holds. If
            // the quote was deleted in between, DeleteAsync finds nothing: 404.
            var deleted = await repository.DeleteAsync(id, ct);

            if (!deleted)
                return Results.NotFound();

            return Results.NoContent();
        })
        .RequireAuthorization(AuthorizationPolicies.CanEditQuotes)
        .MarkDatabaseRetrySafe(); // reads, then one SaveChanges

        // Service read path: same handlers, but only for app-only Entra tokens holding
        // Quotes.Read (policy can-read-quotes-as-service). Used by the BFF's Managed Identity.
        var service = app.MapGroup("/api/service/quotes")
            .RequireAuthorization(AuthorizationPolicies.CanReadQuotesAsService)
            .AddEndpointFilter(LogServiceCallerAsync);
        // Not marked retry-safe: that allowlist is a reviewed contract (DatabaseFailureHandlingTests).
        service.MapGet("/", ListQuotesAsync);
        service.MapGet("/{id:int}", GetQuoteAsync);

        return app;
    }

    // Audit trail of who the API accepted on the service path. Only claims that validation has
    // already checked are written (never the token itself), so a deployment can show which
    // identity, tenant, audience and role were accepted.
    private static ValueTask<object?> LogServiceCallerAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var user = http.User;
        var logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("QuotesApi.ServiceCaller");
        logger.LogInformation(
            "Service read accepted: scheme={Scheme} aud={Audience} tid={Tenant} azp={ClientApp} oid={ObjectId} roles={Roles}",
            user.Identity?.AuthenticationType,
            string.Join(',', user.FindAll("aud").Select(c => c.Value)),
            user.FindFirst(EntraClaimTypes.TenantId)?.Value,
            user.FindFirst(EntraClaimTypes.AuthorizedParty)?.Value,
            user.FindFirst(EntraClaimTypes.ObjectId)?.Value,
            string.Join(',', user.FindAll(EntraClaimTypes.Roles).Select(c => c.Value)));
        return next(context);
    }

    private static async Task<IResult> ListQuotesAsync(
        IQuoteRepository repository,
        int? page,
        int? size,
        CancellationToken ct)
    {
        var requestedPage = page ?? 1;
        var requestedSize = size ?? 10;

        if (!IsValidPagination(requestedPage, requestedSize))
            return InvalidPagination();

        var quotes = await repository.GetAllAsync(requestedPage, requestedSize, ct);

        return Results.Ok(quotes.Select(QuoteResponse.From).ToList());
    }

    // Anonymous list, served through the HybridCache. Validation runs first, so invalid
    // input never reaches the cache. Same JSON as ListQuotesAsync (used by the service path).
    private static async Task<IResult> ListCachedQuotesAsync(
        QuoteListCache cache,
        int? page,
        int? size,
        CancellationToken ct)
    {
        var requestedPage = page ?? 1;
        var requestedSize = size ?? 10;

        if (!IsValidPagination(requestedPage, requestedSize))
            return InvalidPagination();

        return Results.Ok(await cache.GetPageAsync(requestedPage, requestedSize, ct));
    }

    private static async Task<IResult> GetQuoteAsync(
        int id,
        IQuoteRepository repository,
        CancellationToken ct)
    {
        var quote = await repository.GetByIdAsync(id, ct);

        return quote == null ? Results.NotFound() : Results.Ok(QuoteResponse.From(quote));
    }

    private static bool IsValidPagination(int page, int size) => PaginationRules.IsValid(page, size);

    private static IResult InvalidPagination() =>
        Results.ValidationProblem(
            new Dictionary<string, string[]>
            {
                ["pagination"] = new[] { "Invalid page or size. Size must be between 1 and 100." }
            });
}