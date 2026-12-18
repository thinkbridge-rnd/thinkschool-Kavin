using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using QuotesApi.Authorization;
using QuotesApi.Extensions;
using QuotesApi.Models;
using QuotesApi.Repositories;

namespace QuotesApi.Services;

public sealed class CollectionService : ICollectionService
{
    // The custom span around the add-item workflow. Tags hold only resource IDs and the
    // outcome: never the owner key (it contains Entra tenant and object IDs) or exception messages.
    public const string ActivityName = "collections.add_item";
    public const string CollectionIdTag = "quotes.collection.id";
    public const string QuoteIdTag = "quotes.quote.id";
    public const string OutcomeTag = "quotes.add_item.outcome";

    private readonly ICollectionRepository _collections;
    private readonly IQuoteRepository _quotes;
    private readonly IClock _clock;
    private readonly IAuthorizationService _authorization;

    public CollectionService(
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

    // ConfigureAwait(false) throughout: this code has no need to resume on a captured
    // context. Activity.Current is AsyncLocal, so tracing is unaffected.
    public Task<Collection?> GetByIdAsync(int id, CancellationToken ct) =>
        _collections.GetByIdAsync(id, ct);

    public async Task<Collection> CreateAsync(string? name, string ownerId, CancellationToken ct)
    {
        // The constructor enforces the name and owner rules.
        var collection = new Collection(name ?? string.Empty, ownerId);
        await _collections.AddAsync(collection, ct).ConfigureAwait(false);
        return collection;
    }

    public async Task<CollectionItemResult> AddItemAsync(
        int id, int quoteId, ClaimsPrincipal user, CancellationToken ct)
    {
        // A child of the request span; the EF Core command spans below nest under it.
        // Null when no listener samples it, so every use is null-conditional.
        using var activity = TelemetryExtensions.ActivitySource.StartActivity(ActivityName);
        activity?.SetTag(CollectionIdTag, id);
        activity?.SetTag(QuoteIdTag, quoteId);

        try
        {
            var collection = await _collections.GetByIdAsync(id, ct).ConfigureAwait(false);
            if (collection is null)
                return Complete(activity, "collection_not_found", new(CollectionItemStatus.CollectionNotFound));

            // Resource-based check on the loaded collection. Forbidden returns before any write.
            if (!await IsOwnerAsync(user, collection).ConfigureAwait(false))
                return Complete(activity, "forbidden", new(CollectionItemStatus.Forbidden));

            var quote = await _quotes.GetByIdAsync(quoteId, ct).ConfigureAwait(false);
            if (quote is null)
                return Complete(activity, "quote_not_found", new(CollectionItemStatus.QuoteNotFound));

            collection.AddItem(quoteId, _clock.UtcNow);
            await _collections.UpdateAsync(collection, ct).ConfigureAwait(false);

            return Complete(activity, "added", new(CollectionItemStatus.Added, collection));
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

    public async Task<CollectionItemResult> RemoveItemAsync(
        int id, int quoteId, ClaimsPrincipal user, CancellationToken ct)
    {
        var collection = await _collections.GetByIdAsync(id, ct).ConfigureAwait(false);
        if (collection is null)
            return new(CollectionItemStatus.CollectionNotFound);

        // Ownership before anything else about the collection, so a non-owner
        // learns nothing about its items. Forbidden returns before any write.
        if (!await IsOwnerAsync(user, collection).ConfigureAwait(false))
            return new(CollectionItemStatus.Forbidden);

        // Check first so a missing item stays "not found" (not the domain 400).
        if (!collection.ContainsItem(quoteId))
            return new(CollectionItemStatus.ItemNotFound);

        collection.RemoveItem(quoteId);
        await _collections.UpdateAsync(collection, ct).ConfigureAwait(false);
        return new(CollectionItemStatus.Removed, collection);
    }

    private async Task<bool> IsOwnerAsync(ClaimsPrincipal user, Collection collection)
    {
        var ownership = await _authorization
            .AuthorizeAsync(user, collection, AuthorizationPolicies.CanModifyOwnCollection)
            .ConfigureAwait(false);
        return ownership.Succeeded;
    }

    private static CollectionItemResult Complete(Activity? activity, string outcome, CollectionItemResult result)
    {
        activity?.SetTag(OutcomeTag, outcome);
        return result;
    }
}
