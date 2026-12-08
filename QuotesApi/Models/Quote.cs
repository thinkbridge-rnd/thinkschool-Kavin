namespace QuotesApi.Models;

public sealed class Quote
{
    public const int MaxAuthorLength = 200;
    public const int MaxTextLength = 1000;

    public int Id { get; private set; }
    public string Author { get; private set; } = string.Empty;

    // init: only the factory can set Text, and only while creating the quote.
    public string Text { get; private init; } = string.Empty;

    public bool IsDeleted { get; private set; }

    // EF Core uses this constructor when loading a quote. It does not validate,
    // so rows saved before these rules existed can still be read and deleted.
    private Quote()
    {
    }

    public static Result<Quote> Create(string? author, string? text)
    {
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

        return Result<Quote>.Success(new Quote { Author = trimmedAuthor, Text = trimmedText });
    }

    // Soft delete. Calling it again changes nothing.
    public void Delete() => IsDeleted = true;
}
