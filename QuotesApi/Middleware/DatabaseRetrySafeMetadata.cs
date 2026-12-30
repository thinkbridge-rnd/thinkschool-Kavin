namespace QuotesApi.Middleware;

// Endpoint metadata: "if this endpoint fails with a confirmed transient database failure,
// the request changed nothing, so telling the client to retry is safe."
//
// An endpoint may carry it only after its whole workflow has been checked: reads only, or
// writes where every database change belongs to one transaction (one or several SaveChanges
// calls inside it), so that a failure rolls them all back together, and no other side effect.
// Never put it on an authentication endpoint (refresh-token rotation commits in several
// steps, and a retry can turn into reuse detection), and never on a route group. Without
// it, a transient failure is still HTTP 503 but carries no Retry-After.
public sealed class DatabaseRetrySafeMetadata
{
    public static readonly DatabaseRetrySafeMetadata Instance = new();

    private DatabaseRetrySafeMetadata()
    {
    }
}

public static class DatabaseRetrySafeEndpointExtensions
{
    public static TBuilder MarkDatabaseRetrySafe<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(DatabaseRetrySafeMetadata.Instance);
}
