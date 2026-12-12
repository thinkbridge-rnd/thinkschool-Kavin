using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using QuotesApi.Authorization;
using QuotesApi.Middleware;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;

namespace QuotesApi.Extensions;

public static class CollectionEndpointExtensions
{
    public static WebApplication MapCollectionEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/collections");

        // GET stays public. The response has no owner, so owner keys (which contain
        // Entra tenant and object IDs) are never exposed.
        group.MapGet("/{id:int}", async (
            int id,
            ICollectionRepository collections,
            CancellationToken ct) =>
        {
            var collection = await collections.GetByIdAsync(id, ct);
            if (collection is null)
                return Results.NotFound();

            return Results.Ok(ToResponse(collection));
        })
        .MarkDatabaseRetrySafe(); // read only

        // POST create a collection. Policy can-edit-quotes; the caller becomes the owner.
        group.MapPost("/", async (
            CreateCollectionRequest request,
            ClaimsPrincipal user,
            IOwnerResolver owners,
            ICollectionRepository collections,
            CancellationToken ct) =>
        {
            // The owner comes from validated claims only, never from the request body.
            var ownerId = owners.GetOwnerId(user);
            if (ownerId is null)
                return Results.Forbid();

            var collection = new Collection(request.Name ?? string.Empty, ownerId);
            await collections.AddAsync(collection, ct);

            return Results.Created($"/api/collections/{collection.Id}", ToResponse(collection));
        })
        .RequireAuthorization(AuthorizationPolicies.CanEditQuotes)
        .MarkDatabaseRetrySafe(); // one SaveChanges, no other side effect

        // POST add a quote to a collection. Two named policies, checked in this order:
        //   1. can-edit-quotes (endpoint metadata): no token → 401, no permission → 403
        //   2. can-modify-own-collection (resource-based, once the collection is loaded)
        group.MapPost("/{id:int}/items", (
            int id,
            AddCollectionItemRequest request,
            ClaimsPrincipal user,
            AddCollectionItemEndpoint endpoint,
            CancellationToken ct) => endpoint.HandleAsync(id, request, user, ct))
        .RequireAuthorization(AuthorizationPolicies.CanEditQuotes)
        .MarkDatabaseRetrySafe(); // reads, then one SaveChanges

        // DELETE remove a quote from a collection. Same two policies as adding.
        group.MapDelete("/{id:int}/items/{quoteId:int}", async (
            int id,
            int quoteId,
            ClaimsPrincipal user,
            ICollectionRepository collections,
            IAuthorizationService authorization,
            CancellationToken ct) =>
        {
            var collection = await collections.GetByIdAsync(id, ct);
            if (collection is null)
                return Results.NotFound();

            // Ownership before anything else about the collection, so a non-owner
            // learns nothing about its items. Forbid returns before any write.
            var ownership = await authorization.AuthorizeAsync(
                user, collection, AuthorizationPolicies.CanModifyOwnCollection);
            if (!ownership.Succeeded)
                return Results.Forbid();

            // Check first so a missing item keeps returning 404 (not the domain 400).
            if (!collection.ContainsItem(quoteId))
                return Results.NotFound();

            collection.RemoveItem(quoteId);
            await collections.UpdateAsync(collection, ct);
            return Results.NoContent();
        })
        .RequireAuthorization(AuthorizationPolicies.CanEditQuotes)
        .MarkDatabaseRetrySafe(); // reads, then one SaveChanges

        return app;
    }

    internal static CollectionResponse ToResponse(Collection collection)
    {
        var items = collection.Items
            .Select(item => new CollectionItemResponse(item.QuoteId, item.AddedAt))
            .ToArray();

        return new CollectionResponse(collection.Id, collection.Name, items);
    }
}

public sealed class AddCollectionItemEndpoint
{
    // The custom span around this workflow. Tags hold only resource IDs and the outcome:
    // never the owner key (it contains Entra tenant and object IDs) or exception messages.
    public const string ActivityName = "collections.add_item";
    public const string CollectionIdTag = "quotes.collection.id";
    public const string QuoteIdTag = "quotes.quote.id";
    public const string OutcomeTag = "quotes.add_item.outcome";

    private readonly ICollectionRepository _collections;
    private readonly IQuoteRepository _quotes;
    private readonly IClock _clock;
    private readonly IAuthorizationService _authorization;

    public AddCollectionItemEndpoint(
        ICollectionRepository collections,
        IQuoteRepository quotes,
        IClock clock,
        IAuthorizationService authorization)
    {
        _collections = collections;
        _quotes = quotes;
        _clock = clock;
        _authorization = authorization;
    }

    public async Task<IResult> HandleAsync(
        int id, AddCollectionItemRequest request, ClaimsPrincipal user, CancellationToken ct)
    {
        // A child of the request span; the EF Core command spans below nest under it.
        // Null when no listener samples it, so every use is null-conditional.
        using var activity = TelemetryExtensions.ActivitySource.StartActivity(ActivityName);
        activity?.SetTag(CollectionIdTag, id);
        activity?.SetTag(QuoteIdTag, request.QuoteId);

        try
        {
            var collection = await _collections.GetByIdAsync(id, ct);
            if (collection is null)
                return Complete(activity, "collection_not_found", Results.NotFound());

            // Resource-based check on the loaded collection. Forbid returns before any write.
            var ownership = await _authorization.AuthorizeAsync(
                user, collection, AuthorizationPolicies.CanModifyOwnCollection);
            if (!ownership.Succeeded)
                return Complete(activity, "forbidden", Results.Forbid());

            var quote = await _quotes.GetByIdAsync(request.QuoteId, ct);
            if (quote is null)
                return Complete(activity, "quote_not_found", Results.NotFound());

            collection.AddItem(request.QuoteId, _clock.UtcNow);
            await _collections.UpdateAsync(collection, ct);

            return Complete(activity, "added", Results.Ok(CollectionEndpointExtensions.ToResponse(collection)));
        }
        catch (Exception ex)
        {
            // The type only: exception messages can include SQL or data values.
            // ExceptionMiddleware still decides the response.
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag("error.type", ex.GetType().FullName);
            throw;
        }
    }

    private static IResult Complete(Activity? activity, string outcome, IResult result)
    {
        activity?.SetTag(OutcomeTag, outcome);
        return result;
    }
}
