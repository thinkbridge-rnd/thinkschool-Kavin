namespace QuotesApi.Models;

// One broken rule. Field matches the key used in the API's validation response.
public sealed record DomainError(string Field, string Message);

// Either a value or at least one error, never both and never neither.
public sealed class Result<T> where T : class
{
    private readonly T? _value;

    private Result(T? value, IReadOnlyList<DomainError> errors)
    {
        _value = value;
        Errors = errors;
    }

    public bool IsSuccess => _value is not null;
    public IReadOnlyList<DomainError> Errors { get; }

    public T Value => _value
        ?? throw new InvalidOperationException("A failed result has no value. Check IsSuccess first.");

    public static Result<T> Success(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new Result<T>(value, Array.Empty<DomainError>());
    }

    public static Result<T> Failure(IEnumerable<DomainError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);

        // Copy so the caller cannot change the errors later.
        var copy = errors.ToArray();
        if (copy.Length == 0)
            throw new ArgumentException("A failed result needs at least one error.", nameof(errors));
        if (copy.Any(error => error is null))
            throw new ArgumentException("Errors cannot contain null.", nameof(errors));

        // AsReadOnly wraps the copy, so casting Errors back to an array or IList cannot change it.
        return new Result<T>(null, Array.AsReadOnly(copy));
    }
}
