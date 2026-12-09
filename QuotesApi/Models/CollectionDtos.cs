namespace QuotesApi.Models;

// No owner: it comes from the authenticated caller. An "ownerId" property in the
// request body is ignored.
public sealed record CreateCollectionRequest(string? Name);

public sealed record AddCollectionItemRequest(int QuoteId);

public sealed record CollectionResponse(
    int Id,
    string Name,
    IReadOnlyList<CollectionItemResponse> Items);

public sealed record CollectionItemResponse(int QuoteId, DateTimeOffset AddedAt);
