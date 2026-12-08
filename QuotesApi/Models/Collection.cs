namespace QuotesApi.Models;

public sealed class Collection
{
    private const int MaxItems = 50;
    private readonly List<CollectionItem> _items = new();

    public int Id { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public int OwnerId { get; private set; }
    public IReadOnlyList<CollectionItem> Items { get; }

    // EF Core uses this constructor when loading a collection.
    private Collection()
    {
        Items = _items.AsReadOnly();
    }

    public Collection(string name, int ownerId) : this()
    {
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
