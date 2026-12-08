# Quotes API

An ASP.NET Core Minimal API for storing quotes and grouping them into collections. It uses .NET 10, EF Core, and SQLite.

## Collection API

| Request | JSON body | Success |
| --- | --- | --- |
| `POST /api/collections` | `{"name":"Motivational Quotes","ownerId":1}` | `201 Created` with the collection |
| `GET /api/collections/{id}` | None | `200 OK` with the collection and its items |
| `POST /api/collections/{id}/items` | `{"quoteId":2}` | `200 OK` with the updated collection |
| `DELETE /api/collections/{id}/items/{quoteId}` | None | `204 No Content` |

A collection name must contain 3 to 80 characters and cannot be blank. Each collection holds at most 50 distinct quote IDs. The quote must exist when it is added. The collection controls additions and removals, and each item stores the quote ID and the UTC time it was added.

The creation response includes a `Location` header that points to the collection's GET route. A missing collection, quote, or item returns `404` where required.

Domain rule violations, including adding a quote already present in the collection, return `400` with `application/problem+json`. Concurrent writes return `409` with `application/problem+json` when a request saves against an older collection version or two requests try to insert the same quote at once.

## Run locally with a temporary database

In PowerShell, run these commands from the directory that contains `QuotesApi.csproj`.

```powershell
dotnet build
$db = Join-Path ([System.IO.Path]::GetTempPath()) "quotes-manual-$([guid]::NewGuid()).db"
$env:ConnectionStrings__DefaultConnection = "Data Source=$db"
dotnet run --no-build --no-launch-profile -- --urls http://127.0.0.1:5080
```

The app applies pending migrations at startup. `AddCollections` creates the `Collections` and `CollectionItems` tables and preserves existing quotes. To apply migrations explicitly, run `dotnet ef database update --connection "$env:ConnectionStrings__DefaultConnection"` after setting the temporary connection string and before starting the server.

## Try it with curl.exe

Run these commands in a second PowerShell terminal once the server is listening.

```powershell
$base = 'http://127.0.0.1:5080'
$json = @('-H', 'Content-Type: application/json', '--data-binary', '@-')

$quoteId = ('{"author":"Thinkschool","text":"Small steps count."}' |
    curl.exe -fsS @json "$base/api/quotes" | ConvertFrom-Json).id
$collectionId = ('{"name":"Motivational Quotes","ownerId":1}' |
    curl.exe -fsS @json "$base/api/collections" | ConvertFrom-Json).id

$item = @{ quoteId = $quoteId } | ConvertTo-Json -Compress
$itemsUrl = "$base/api/collections/$collectionId/items"
$item | curl.exe -sSi @json $itemsUrl               # 200
curl.exe -sSi "$base/api/collections/$collectionId" # 200, includes the item
$item | curl.exe -sSi @json $itemsUrl               # 400, with headers and body
curl.exe -sSi -X DELETE "$itemsUrl/$quoteId"         # 204
curl.exe -sSi "$base/api/quotes/$quoteId"            # 200
```

The manual verification used quote ID `2` and collection ID `1`. The duplicate request returned HTTP `400 Bad Request` with content type `application/problem+json` and this response body.

```json
{"title":"Collection rule violated","status":400,"detail":"This quote is already in the collection.","instance":"/api/collections/1/items"}
```

## Tests

```powershell
dotnet build .\QuotesApi.Tests\QuotesApi.Tests.csproj -c Release
dotnet test .\QuotesApi.Tests\QuotesApi.Tests.csproj -c Release --no-build --no-restore -p:TestingPlatformDotnetTestSupport=true
```

The xUnit tests cover domain rules, API responses, concurrent updates, dependency lifetimes, and the existing quote routes. Integration tests use a fixed clock and an isolated SQLite database.

## Known limitations

- `ownerId` comes from the request body. The exercise has no owner authentication or authorization.
- Deleting a quote can leave its ID in a collection. The item can still be removed using the collection endpoint.
