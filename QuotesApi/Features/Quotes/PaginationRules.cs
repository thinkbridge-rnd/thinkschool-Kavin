namespace QuotesApi.Features.Quotes;

// One definition of a valid page request, shared by the HTTP endpoints and the query handler,
// so a handler called directly through MediatR is as safe as one called through HTTP.
public static class PaginationRules
{
    public const int MaxSize = 100;

    // The long multiplication rejects pages whose offset would overflow int.
    public static bool IsValid(int page, int size) =>
        page >= 1 && size >= 1 && size <= MaxSize && (long)(page - 1) * size <= int.MaxValue;
}
