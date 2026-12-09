namespace QuotesApi.Models;

public sealed class Quote
{
    public const int MaxAuthorLength = 200;
    public const int MaxTextLength = 1000;
    public const int MaxOwnerIdLength = 100;

    public int Id { get; private set; }
    public string Author { get; private set; } = string.Empty;

    // init: only the factory can set Text, and only while creating the quote.
    public string Text { get; private init; } = string.Empty;

    public bool IsDeleted { get; private set; }

    // Who created the quote, as an owner key from validated claims (see
    // QuoteOwnerResolver), for example "internal:7". null for quotes created before
    // ownership was recorded: those have no known owner, so nobody owns them.
    public string? OwnerId { get; private init; }

    // EF Core uses this constructor when loading a quote. It does not validate,
    // so rows saved before these rules existed can still be read and deleted.
    private Quote()
    {
    }

    // ownerId is not user input: it comes from the authenticated caller, so a
    // missing one is a programming error (exception), not a validation error.
    public static Result<Quote> Create(string? author, string? text, string ownerId)
    {
        if (string.IsNullOrWhiteSpace(ownerId))
            throw new ArgumentException("An owner is required.", nameof(ownerId));
        if (ownerId.Length > MaxOwnerIdLength)
            throw new ArgumentException($"Owner IDs must be {MaxOwnerIdLength} characters or fewer.", nameof(ownerId));

        var trimmedAuthor = author?.Trim() ?? string.Empty;
        var trimmedText = text?.Trim() ?? string.Empty;
        var errors = new List<DomainError>();

        if (trimmedAuthor.Length == 0)
            errors.Add(new DomainError("author", "Author is required."));
        else if (trimmedAuthor.Length > MaxAuthorLength)
            errors.Add(new DomainError("author", $"Author must be {MaxAuthorLength} characters or fewer."));

        if (trimmedText.Length == 0)
            errors.Add(new DomainError("text", "Text is required."));
        else if (trimmedText.Length > MaxTextLength)
            errors.Add(new DomainError("text", $"Text must be {MaxTextLength} characters or fewer."));

        if (errors.Count > 0)
            return Result<Quote>.Failure(errors);

        return Result<Quote>.Success(new Quote { Author = trimmedAuthor, Text = trimmedText, OwnerId = ownerId });
    }

    // Exact, case-sensitive comparison of owner keys. A quote without an owner is
    // owned by nobody.
    public bool IsOwnedBy(string ownerId) =>
        OwnerId is not null && string.Equals(OwnerId, ownerId, StringComparison.Ordinal);

    // Soft delete. Calling it again changes nothing.
    public void Delete() => IsDeleted = true;
}
