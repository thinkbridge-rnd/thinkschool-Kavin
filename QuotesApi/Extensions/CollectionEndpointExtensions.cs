using System.Security.Claims;
using QuotesApi.Authorization;
using QuotesApi.Middleware;
using QuotesApi.Models;
using QuotesApi.Services;

namespace QuotesApi.Extensions;

// HTTP concerns only: routes, claims to owner key, status codes and response mapping.
// The workflows live in ICollectionService.
public static class CollectionEndpointExtensions
{
    public static WebApplication MapCollectionEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/collections");

        // GET stays public. The response has no owner, so owner keys (which contain
        // Entra tenant and object IDs) are never exposed.
        group.MapGet("/{id:int}", async (
            int id,
            ICollectionService collections,
            CancellationToken ct) =>
        {
            var collection = await collections.GetByIdAsync(id, ct);
            return collection is null
                ? Results.NotFound()
                : Results.Ok(ToResponse(collection));
        })
        .MarkDatabaseRetrySafe(); // read only

        // POST create a collection. Policy can-edit-quotes; the caller becomes the owner.
        group.MapPost("/", async (
            CreateCollectionRequest request,
            ClaimsPrincipal user,
            IOwnerResolver owners,
            ICollectionService collections,
            CancellationToken ct) =>
        {
            // The owner comes from validated claims only, never from the request body.
            var ownerId = owners.GetOwnerId(user);
            if (ownerId is null)
                return Results.Forbid();

            var collection = await collections.CreateAsync(request.Name, ownerId, ct);
            return Results.Created($"/api/collections/{collection.Id}", ToResponse(collection));
        })
        .RequireAuthorization(AuthorizationPolicies.CanEditQuotes)
        .MarkDatabaseRetrySafe(); // one SaveChanges, no other side effect

        // POST add a quote to a collection. Two named policies, checked in this order:
        //   1. can-edit-quotes (endpoint metadata): no token → 401, no permission → 403
        //   2. can-modify-own-collection (resource-based, once the collection is loaded)
        group.MapPost("/{id:int}/items", async (
            int id,
            AddCollectionItemRequest request,
            ClaimsPrincipal user,
            ICollectionService collections,
            CancellationToken ct) =>
        {
            var result = await collections.AddItemAsync(id, request.QuoteId, user, ct);
            return result.Status switch
            {
                CollectionItemStatus.Added => Results.Ok(ToResponse(result.Collection!)),
                CollectionItemStatus.Forbidden => Results.Forbid(),
                _ => Results.NotFound() // collection or quote not found
            };
        })
        .RequireAuthorization(AuthorizationPolicies.CanEditQuotes)
        .MarkDatabaseRetrySafe(); // reads, then one SaveChanges

        // DELETE remove a quote from a collection. Same two policies as adding.
        group.MapDelete("/{id:int}/items/{quoteId:int}", async (
            int id,
            int quoteId,
            ClaimsPrincipal user,
            ICollectionService collections,
            CancellationToken ct) =>
        {
            var result = await collections.RemoveItemAsync(id, quoteId, user, ct);
            return result.Status switch
            {
                CollectionItemStatus.Removed => Results.NoContent(),
                CollectionItemStatus.Forbidden => Results.Forbid(),
                _ => Results.NotFound() // collection or item not found
            };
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
