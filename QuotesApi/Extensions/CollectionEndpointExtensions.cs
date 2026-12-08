using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;

namespace QuotesApi.Extensions;

public static class CollectionEndpointExtensions
{
    public static WebApplication MapCollectionEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/collections");

        group.MapGet("/{id:int}", async (
            int id,
            ICollectionRepository collections,
            CancellationToken ct) =>
        {
            var collection = await collections.GetByIdAsync(id, ct);
            if (collection is null)
                return Results.NotFound();

            return Results.Ok(ToResponse(collection));
        });

        group.MapPost("/", async (
            CreateCollectionRequest request,
            ICollectionRepository collections,
            CancellationToken ct) =>
        {
            var collection = new Collection(request.Name ?? string.Empty, request.OwnerId);
            await collections.AddAsync(collection, ct);

            return Results.Created($"/api/collections/{collection.Id}", ToResponse(collection));
        });

        group.MapPost("/{id:int}/items", (
            int id,
            AddCollectionItemRequest request,
            AddCollectionItemEndpoint endpoint,
            CancellationToken ct) => endpoint.HandleAsync(id, request, ct));

        group.MapDelete("/{id:int}/items/{quoteId:int}", async (
            int id,
            int quoteId,
            ICollectionRepository collections,
            CancellationToken ct) =>
        {
            var collection = await collections.GetByIdAsync(id, ct);
            if (collection is null)
                return Results.NotFound();

            // Check first so a missing item keeps returning 404 (not the domain 400).
            if (!collection.ContainsItem(quoteId))
                return Results.NotFound();

            collection.RemoveItem(quoteId);
            await collections.UpdateAsync(collection, ct);
            return Results.NoContent();
        });

        return app;
    }

    internal static CollectionResponse ToResponse(Collection collection)
    {
        var items = collection.Items
            .Select(item => new CollectionItemResponse(item.QuoteId, item.AddedAt))
            .ToArray();

        return new CollectionResponse(collection.Id, collection.Name, collection.OwnerId, items);
    }
}

public sealed class AddCollectionItemEndpoint
{
    private readonly ICollectionRepository _collections;
    private readonly IQuoteRepository _quotes;
    private readonly IClock _clock;

    public AddCollectionItemEndpoint(
        ICollectionRepository collections,
        IQuoteRepository quotes,
        IClock clock)
    {
        _collections = collections;
        _quotes = quotes;
        _clock = clock;
    }

    public async Task<IResult> HandleAsync(int id, AddCollectionItemRequest request, CancellationToken ct)
    {
        var collection = await _collections.GetByIdAsync(id, ct);
        if (collection is null)
            return Results.NotFound();

        var quote = await _quotes.GetByIdAsync(request.QuoteId, ct);
        if (quote is null)
            return Results.NotFound();

        collection.AddItem(request.QuoteId, _clock.UtcNow);
        await _collections.UpdateAsync(collection, ct);

        return Results.Ok(CollectionEndpointExtensions.ToResponse(collection));
    }
}
