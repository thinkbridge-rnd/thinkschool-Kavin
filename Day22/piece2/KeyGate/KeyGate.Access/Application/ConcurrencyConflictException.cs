namespace KeyGate.Access.Application;

// The client was changed by another request after it was loaded (its Version no longer
// matches). The caller must reload and decide again: the change is never retried blindly.
internal sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException(Exception innerException)
        : base("The API client was changed by another request.", innerException)
    {
    }
}
