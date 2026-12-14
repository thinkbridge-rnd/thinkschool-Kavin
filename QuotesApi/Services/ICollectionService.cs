using System.Security.Claims;
using QuotesApi.Models;

namespace QuotesApi.Services;

public enum CollectionItemStatus
{
    Added,
    Removed,
    CollectionNotFound,
    Forbidden,
    QuoteNotFound,
    ItemNotFound
}

// Collection is set only for Added and Removed.
public sealed record CollectionItemResult(CollectionItemStatus Status, Collection? Collection = null);

// The collection application service: orchestrates repositories, the ownership policy and
// the domain model. Endpoints keep the HTTP concerns (routes, claims to owner key, status
// codes); every rule about what a valid collection is stays in the Collection aggregate.
// Every method forwards the caller's token unchanged to the repositories and EF Core.
public interface ICollectionService
{
    Task<Collection?> GetByIdAsync(int id, CancellationToken ct);

    // ownerId must come from validated claims, never from the request body.
    Task<Collection> CreateAsync(string? name, string ownerId, CancellationToken ct);

    Task<CollectionItemResult> AddItemAsync(int id, int quoteId, ClaimsPrincipal user, CancellationToken ct);

    Task<CollectionItemResult> RemoveItemAsync(int id, int quoteId, ClaimsPrincipal user, CancellationToken ct);
}
