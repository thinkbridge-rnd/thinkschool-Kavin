namespace QuotesApi.Models;

public sealed class CollectionDomainException : Exception
{
    public CollectionDomainException(string message) : base(message)
    {
    }
}
