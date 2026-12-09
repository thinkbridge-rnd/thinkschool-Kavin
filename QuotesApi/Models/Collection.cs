namespace QuotesApi.Models;

public sealed class Collection
{
    private const int MaxItems = 50;
    public const int MaxOwnerIdLength = Quote.MaxOwnerIdLength;
    private readonly List<CollectionItem> _items = new();

    public int Id { get; private set; }
    public string Name { get; private set; } = string.Empty;
    // Who created the collection, as an owner key from validated claims (see
    // OwnerResolver), for example "internal:7". null for collections created before
    // Day 3 piece 3: their owner was supplied by the client and cannot be trusted,
    // so nobody owns them. init: the owner never changes after creation, so it
    // cannot change between the ownership check and the update.
    public string? OwnerId { get; private init; }
    public IReadOnlyList<CollectionItem> Items { get; }

    // EF Core uses this constructor when loading a collection.
    private Collection()
    {
        Items = _items.AsReadOnly();
    }

    // ownerId is not user input: it comes from the authenticated caller, so a
    // missing one is a programming error (exception), not a validation error.
    public Collection(string name, string ownerId) : this()
    {
        if (string.IsNullOrWhiteSpace(ownerId))
            throw new ArgumentException("An owner is required.", nameof(ownerId));
        if (ownerId.Length > MaxOwnerIdLength)
            throw new ArgumentException($"Owner IDs must be {MaxOwnerIdLength} characters or fewer.", nameof(ownerId));

        if (string.IsNullOrWhiteSpace(name))
            throw new CollectionDomainException("Collection name is required.");

        if (name.Length < 3 || name.Length > 80)
            throw new CollectionDomainException("Collection name must be between 3 and 80 characters.");

        Name = name;
        OwnerId = ownerId;
    }

    public void AddItem(int quoteId, DateTimeOffset addedAt)
    {
        if (_items.Exists(item => item.QuoteId == quoteId))
            throw new CollectionDomainException("This quote is already in the collection.");

        if (_items.Count >= MaxItems)
            throw new CollectionDomainException("A collection can contain at most 50 items.");

        _items.Add(new CollectionItem(quoteId, addedAt.ToUniversalTime()));
    }

    // Exact, case-sensitive comparison of owner keys. A collection without an
    // owner (legacy) is owned by nobody.
    public bool IsOwnedBy(string ownerId) =>
        OwnerId is not null && string.Equals(OwnerId, ownerId, StringComparison.Ordinal);

    public bool ContainsItem(int quoteId) =>
        _items.Exists(item => item.QuoteId == quoteId);

    public void RemoveItem(int quoteId)
    {
        int index = _items.FindIndex(item => item.QuoteId == quoteId);
        if (index < 0)
            throw new CollectionDomainException("This quote is not in the collection.");

        _items.RemoveAt(index);
    }
}
