using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using QuotesApi.Authorization;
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
        group.MapGet("/", async (
            IQuoteRepository repository,
            int? page,
            int? size,
            CancellationToken ct) =>
        {
            var requestedPage = page ?? 1;
            var requestedSize = size ?? 10;

            if (requestedPage < 1 || requestedSize < 1 || requestedSize > 100 ||
                (long)(requestedPage - 1) * requestedSize > int.MaxValue)
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        ["pagination"] = new[]
                        {
                            "Invalid page or size. Size must be between 1 and 100."
                        }
                    });
            }

            var quotes = await repository
                .GetAllAsync(requestedPage, requestedSize, ct);

            return Results.Ok(quotes.Select(QuoteResponse.From).ToList());
        })
        .MarkDatabaseRetrySafe(); // read only

        // GET quote by ID
        group.MapGet("/{id:int}", async (
            int id,
            IQuoteRepository repository,
            CancellationToken ct) =>
        {
            var quote = await repository.GetByIdAsync(id, ct);

            if (quote == null)
                return Results.NotFound();

            return Results.Ok(QuoteResponse.From(quote));
        })
        .MarkDatabaseRetrySafe(); // read only

        // POST create a quote. Policy can-edit-quotes; the caller becomes the owner.
        group.MapPost("/", async (
            CreateQuoteRequest request,
            ClaimsPrincipal user,
            IOwnerResolver owners,
            QuoteCreationService creation,
            CancellationToken ct) =>
        {
            // The owner comes from validated claims only. The request body has no
            // owner field; anything extra in the JSON is ignored.
            var ownerId = owners.GetOwnerId(user);
            if (ownerId is null)
                return Results.Forbid();

            var result = await creation.CreateAsync(request, ownerId, ct);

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
        .MarkDatabaseRetrySafe(); // one SaveChanges, no other side effect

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

        return app;
    }
}