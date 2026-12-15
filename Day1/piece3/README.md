# Day 1, Piece 3 — ASP.NET Core Minimal API

## Mentor feedback and investigation

> Looks DI not implemented

The [original submission at b3ea36e](https://github.com/vrkavin003-hub/QuotesApi/tree/b3ea36e197d1afe6651f757af05956892166e31a) already calls `AddInfrastructure` ([Program.cs:8](https://github.com/vrkavin003-hub/QuotesApi/blob/b3ea36e197d1afe6651f757af05956892166e31a/Program.cs#L8)), registers the scoped repository ([InfrastructureExtensions.cs:19](https://github.com/vrkavin003-hub/QuotesApi/blob/b3ea36e197d1afe6651f757af05956892166e31a/Extensions/InfrastructureExtensions.cs#L19)), and injects it into every quote route ([QuoteEndpointExtensions.cs:14–94](https://github.com/vrkavin003-hub/QuotesApi/blob/b3ea36e197d1afe6651f757af05956892166e31a/Extensions/QuoteEndpointExtensions.cs#L14-L94)). GitHub served the original source blobs. That commit had no README or tests explaining the wiring. The verified gap was review evidence. The specific view the mentor saw is unknown.

The organization repository's current API also uses scoped DI. Its GET and DELETE routes receive the repository directly, and POST receives a `QuoteCreationService` that receives the repository. Its write endpoints require authorization. This assessment runs the original Day 1 code and migration in an independent [solution](Day1.slnx). It pins both EF Core packages to 10.0.16, the version used by the organization API, and adds focused tests. The root API, authentication, schema, solution, and CI are untouched.

## Dependency injection

ASP.NET Core binds the repository parameter from the request scope. Repository calls use the scoped EF Core context. The context tracks database changes inside that request and is disposed when the scope ends.

[Scoped registration](QuotesApi/Extensions/InfrastructureExtensions.cs#L13-L21), called by [startup](QuotesApi/Program.cs#L8).

```csharp
services.AddScoped<IQuoteRepository, QuoteRepository>();
```

[Repository contract](QuotesApi/Repositories/IQuoteRepository.cs#L5-L18).

```csharp
public interface IQuoteRepository
{
    Task<List<Quote>> GetAllAsync(
        int page, int size, CancellationToken ct);

    Task<Quote?> GetByIdAsync(
        int id, CancellationToken ct);

    Task<Quote> CreateAsync(
        Quote quote, CancellationToken ct);

    Task<bool> DeleteAsync(
        int id, CancellationToken ct);
}
```

[Constructor injection](QuotesApi/Repositories/QuoteRepository.cs#L12-L18).

```csharp
public QuoteRepository(
    QuoteDbContext context,
    ILogger<QuoteRepository> logger)
{
    _context = context;
    _logger = logger;
}
```

[Endpoint injection example](QuotesApi/Extensions/QuoteEndpointExtensions.cs#L40-L51).

```csharp
group.MapGet("/{id:int}", async (
    int id,
    IQuoteRepository repository,
    CancellationToken ct) =>
{
    var quote = await repository.GetByIdAsync(id, ct);

    if (quote == null)
        return Results.NotFound();

    return Results.Ok(quote);
});
```

## Requirement verification

| # | Requirement | Result | Source and verification |
| --- | --- | --- | --- |
| 1 | ASP.NET Core 10 Minimal API | PASS | [Web SDK and net10.0](QuotesApi/QuotesApi.csproj#L1-L4), [startup](QuotesApi/Program.cs#L6-L10), Release build |
| 2 | EF Core SQLite | PASS | [SQLite setup](QuotesApi/Extensions/InfrastructureExtensions.cs#L13-L17), provider assertion |
| 3 | Apply migrations on startup | PASS | [Startup migration](QuotesApi/Program.cs#L14-L21), applied migration query and Kestrel startup log |
| 4 | GET paginated quotes | PASS | [List handler](QuotesApi/Extensions/QuoteEndpointExtensions.cs#L14-L37), live 200 |
| 5 | POST author and text | PASS | [Create handler](QuotesApi/Extensions/QuoteEndpointExtensions.cs#L54-L80), live 201 with Location |
| 6 | GET quote by ID | PASS | [Lookup handler](QuotesApi/Extensions/QuoteEndpointExtensions.cs#L40-L51), live 200 and 404 |
| 7 | DELETE quote by ID | PASS | [Delete handler](QuotesApi/Extensions/QuoteEndpointExtensions.cs#L83-L94), live 204 and lookup after deletion |
| 8 | IQuoteRepository | PASS | [Interface](QuotesApi/Repositories/IQuoteRepository.cs#L5-L18) |
| 9 | Concrete repository with injected context | PASS | [Implementation and constructor](QuotesApi/Repositories/QuoteRepository.cs#L7-L18), same-context tracking test |
| 10 | Scoped DI | PASS | [AddScoped](QuotesApi/Extensions/InfrastructureExtensions.cs#L19), same-scope and different-scope tests, repository replacement exercises all four routes |
| 11 | ValidationProblemDetails | PASS | [Pagination](QuotesApi/Extensions/QuoteEndpointExtensions.cs#L20-L30) and [field validation](QuotesApi/Extensions/QuoteEndpointExtensions.cs#L59-L68), both live 400 responses |
| 12 | Cancellation through async EF Core | PASS | [Repository methods](QuotesApi/Repositories/QuoteRepository.cs#L20-L61), request token equality verified by EF command interceptor |
| 13 | Structured ILogger logging | PASS | [Named QuoteId templates](QuotesApi/Repositories/QuoteRepository.cs#L39-L65) and [method/path error template](QuotesApi/Middleware/ExceptionMiddleware.cs#L29-L35) |
| 14 | Exception middleware and ProblemDetails | PASS | [Generic 500 response](QuotesApi/Middleware/ExceptionMiddleware.cs#L29-L56), controlled Production failure test verifies absence of internal error text |
| 15 | Program.cs under 120 lines | PASS | [Program.cs](QuotesApi/Program.cs) has 25 lines |
| 16 | AddInfrastructure extension | PASS | [Extension](QuotesApi/Extensions/InfrastructureExtensions.cs#L9-L23) and [startup call](QuotesApi/Program.cs#L8) |
| 17 | MapQuoteEndpoints extension | PASS | [Extension](QuotesApi/Extensions/QuoteEndpointExtensions.cs#L8-L11) and [startup call](QuotesApi/Program.cs#L23) |

See the [four focused tests](QuotesApi.Tests/DependencyInjectionTests.cs) and the [isolated SQLite test host](QuotesApi.Tests/QuotesApiFactory.cs).

## Local verification

Run from this assessment folder.

```powershell
dotnet restore Day1.slnx
dotnet build Day1.slnx --configuration Release --no-restore
dotnet test Day1.slnx --configuration Release --no-build --no-restore -p:TestingPlatformDotnetTestSupport=true
```

Local restore used the existing NuGet cache. Release builds of both the assessment and organization solutions had 0 warnings and 0 errors. The Day 1 suite passed 4 of 4 tests. The existing organization suites passed 306 unit, 29 domain, and 446 SQLite integration tests. The existing SQL Server suite requires Docker. The Docker engine was unavailable, so that suite was not run.

For a manual run, point this process at a fresh SQLite database.

```powershell
$db = Join-Path ([IO.Path]::GetTempPath()) "day1-quotes-$([guid]::NewGuid()).db"
$env:ConnectionStrings__DefaultConnection = "Data Source=$db"
dotnet run --project QuotesApi/QuotesApi.csproj --configuration Release --no-build -- --urls http://127.0.0.1:5080
```

The verification run used an automatically assigned port, opened a fresh SQLite file, and logged `Applying migration '20261207064941_InitialCreate'`. The temporary API process stopped after the requests below. Each block comes from the actual `curl.exe --include` capture.

### POST /api/quotes

```http
HTTP/1.1 201 Created
Content-Type: application/json; charset=utf-8
Date: Mon, 14 Dec 2026 15:13:05 GMT
Server: Kestrel
Location: /api/quotes/1
Transfer-Encoding: chunked

{"id":1,"author":"Kavin V","text":"I learn by doing."}
```


### GET /api/quotes?page=1&size=10

```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8
Date: Mon, 14 Dec 2026 15:13:06 GMT
Server: Kestrel
Transfer-Encoding: chunked

[{"id":1,"author":"Kavin V","text":"I learn by doing."}]
```


### GET /api/quotes/1

```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8
Date: Mon, 14 Dec 2026 15:13:06 GMT
Server: Kestrel
Transfer-Encoding: chunked

{"id":1,"author":"Kavin V","text":"I learn by doing."}
```


### DELETE /api/quotes/1

```http
HTTP/1.1 204 No Content
Date: Mon, 14 Dec 2026 15:13:06 GMT
Server: Kestrel

```


### GET /api/quotes/1 after deletion

```http
HTTP/1.1 404 Not Found
Content-Length: 0
Date: Mon, 14 Dec 2026 15:13:06 GMT
Server: Kestrel

```


### POST with blank author and text

```http
HTTP/1.1 400 Bad Request
Content-Type: application/problem+json
Date: Mon, 14 Dec 2026 15:13:06 GMT
Server: Kestrel
Transfer-Encoding: chunked

{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"One or more validation errors occurred.","status":400,"errors":{"author":["Author is required."],"text":["Text is required."]},"traceId":"00-6b973b6dd541601f86bd1e23a7005ee3-29882bb6fcebbdfb-00"}
```


### GET /api/quotes?page=0&size=101

```http
HTTP/1.1 400 Bad Request
Content-Type: application/problem+json
Date: Mon, 14 Dec 2026 15:13:06 GMT
Server: Kestrel
Transfer-Encoding: chunked

{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"One or more validation errors occurred.","status":400,"errors":{"pagination":["Invalid page or size. Size must be between 1 and 100."]},"traceId":"00-1b1f3e7bff95aea5a40e49aae8a37ff4-0897b0643845ff96-00"}
```

## Review questions

- How does a Minimal API bind an IQuoteRepository route parameter?
- Why do a scoped repository and its DbContext share the same request lifetime?
- What proves the endpoints use the configured repository?
- How does the request cancellation token reach an EF Core command?
- Why does the 500 response omit the exception message?
