namespace QuotesApi.Models;

public sealed record CreateCollectionRequest(string? Name, int OwnerId);

public sealed record AddCollectionItemRequest(int QuoteId);

public sealed record CollectionResponse(
    int Id,
    string Name,
    int OwnerId,
    IReadOnlyList<CollectionItemResponse> Items);

public sealed record CollectionItemResponse(int QuoteId, DateTimeOffset AddedAt);
