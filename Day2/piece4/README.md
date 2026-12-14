# Day 2 Piece 4: AI-assisted refactor, anemic to rich (resubmission)

Branch `fix/day2-rich-quote` (from `main` at `1e52418`). Original work: commit `8e399a6`, [PR #5](https://github.com/thinkbridge-rnd/thinkschool-Kavin/pull/5) (`day2-rich-domain-model`, merged as `37fd0e4`).

## Mentor feedback and correction
Feedback: *"Not able to see the requirement changes in the code level."*

The code already met the requirements; the evidence did not point to it. This piece changes **no production code**. It adds this README with direct source links and a before/after comparison, and corrects one unsupported sentence in `WHY.md`. Links below are permalinks to commit `1e52418`.

## Requirement-to-code mapping
| Requirement | Source |
|---|---|
| Text 1–1000 characters | [`Quote.cs#L46-L49`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/1e52418239f924c2db778aed342b9cd1918d2418/QuotesApi/Models/Quote.cs#L46-L49), `MaxTextLength` at [L6](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/1e52418239f924c2db778aed342b9cd1918d2418/QuotesApi/Models/Quote.cs#L6) |
| Author 1–200 characters | [`Quote.cs#L41-L44`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/1e52418239f924c2db778aed342b9cd1918d2418/QuotesApi/Models/Quote.cs#L41-L44), `MaxAuthorLength` at [L5](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/1e52418239f924c2db778aed342b9cd1918d2418/QuotesApi/Models/Quote.cs#L5) |
| Text cannot change after creation | [`Quote.cs#L13`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/1e52418239f924c2db778aed342b9cd1918d2418/QuotesApi/Models/Quote.cs#L13) `{ get; private init; }` |
| `Quote.Create` returns a quote or domain errors | [`Quote.cs#L30-L55`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/1e52418239f924c2db778aed342b9cd1918d2418/QuotesApi/Models/Quote.cs#L30-L55), `Result<Quote>` / `DomainError` |
| No other way to construct | private constructor, [`Quote.cs#L24-L26`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/1e52418239f924c2db778aed342b9cd1918d2418/QuotesApi/Models/Quote.cs#L24-L26) |
| Controlled soft delete | [`Quote.cs#L15`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/1e52418239f924c2db778aed342b9cd1918d2418/QuotesApi/Models/Quote.cs#L15) (`private set`), [`L63`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/1e52418239f924c2db778aed342b9cd1918d2418/QuotesApi/Models/Quote.cs#L63) `Delete()`; [`QuoteRepository.cs#L63`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/1e52418239f924c2db778aed342b9cd1918d2418/QuotesApi/Repositories/QuoteRepository.cs#L63); filter [`QuoteDbContext.cs#L35`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/1e52418239f924c2db778aed342b9cd1918d2418/QuotesApi/Data/QuoteDbContext.cs#L35) |
| Endpoint and service use the factory | [`QuoteEndpointExtensions.cs#L77`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/1e52418239f924c2db778aed342b9cd1918d2418/QuotesApi/Extensions/QuoteEndpointExtensions.cs#L77) → [`QuoteCreationService.cs#L24`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/1e52418239f924c2db778aed342b9cd1918d2418/QuotesApi/Services/QuoteCreationService.cs#L24) |
| Collection workflow compatible | Collections only reference active quotes; see tests below |

## Code excerpts
### Factory, validation and domain errors (`Quote.cs`)
```csharp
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
```
### Immutable Text, private constructor, soft delete (`Quote.cs`)
```csharp
    // init: only the factory can set Text, and only while creating the quote.
    public string Text { get; private init; } = string.Empty;

    public bool IsDeleted { get; private set; }
    private Quote()
    {
    }
    // Soft delete. Calling it again changes nothing.
    public void Delete() => IsDeleted = true;
```
### Hidden when deleted (`QuoteDbContext.cs`) and soft delete call (`QuoteRepository.cs`)
```csharp
        modelBuilder.Entity<Quote>().HasQueryFilter(q => !q.IsDeleted);
        // Soft delete: the row stays in the database with IsDeleted = true.
        quote.Delete();
        await _context.SaveChangesAsync(ct);
```
### Endpoint to service to factory
```csharp
// QuoteEndpointExtensions.cs
            var result = await creation.CreateAsync(request, ownerId, ct);
// QuoteCreationService.cs
        var result = Quote.Create(request.Author, request.Text, ownerId);
        if (!result.IsSuccess)
            return result;
```

## Before and after (`8e399a6^` vs `8e399a6`)
Before (`git show 8e399a6^:QuotesApi/Models/Quote.cs`):
```csharp
public class Quote
{
    public int Id { get; set; }
    public string Author { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
}
```
Public setters and a public constructor: any code could build a quote with empty text or change `Text`. Validation lived only in the endpoint. After: the constructor is private, `Text` is `private init`, `Id`/`Author`/`IsDeleted` are `private set`, and `Quote.Create` is the only way in. Reproduce with `git diff 8e399a6^ 8e399a6 -- QuotesApi/Models/Quote.cs`.

## Why `Create` has a third parameter (`ownerId`)
The Day 2 requirement describes `Quote.Create(author, text)`. Later assessments (Day 3 ownership authorization) added `ownerId` so that a quote records who created it and only that caller can edit or delete it. The value comes from validated claims (`IOwnerResolver`), never from the request body, so a missing one is a programming error (`ArgumentException`), not a validation error. Author/text rules and the `Result<Quote>` return are unchanged. This is a **known, deliberate deviation** from the literal two-argument signature; no overload was added because it would allow quotes without an owner.

## WHY.md
[`QuotesApi/WHY.md`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/fix/day2-rich-quote/QuotesApi/WHY.md) (full text, 219 words):

> # Why I Refactored Quote into a Rich Domain Model
> 
> Before refactoring, the Quote entity contained public properties, while validation was handled inside the API endpoint. Other parts of the application could create invalid quotes without following these rules.
> 
> I moved validation into the Quote.Create factory method. It validates author and text lengths and returns either a valid quote or domain errors. Private accessors and private init protect the quote from unwanted changes after creation.
> 
> One possible bug in the previous model was that a background service could create a quote with empty text and save it directly to the database. The rich model prevents this during normal object creation.
> 
> I implemented soft deletion to preserve database records and used an EF Core query filter to hide deleted quotes from normal queries.
> 
> While reviewing Claude's implementation, I identified that the read-only error collection could still be modified through casting. I requested a read-only wrapper and a regression test.
> 
> Reviewing soft deletion, I noticed two simultaneous DELETE requests can both return 204. The final state is the same, so I documented it in the README instead of adding a concurrency token.
> 
> This exercise helped me understand encapsulation, domain invariants and aggregate boundaries. I also learned that reviewing AI-generated code and verifying its behaviour through tests are essential software development practices.

Correction: the earlier text credited Copilot with finding a pre-existing concurrency issue. PR #5 has no review or comments, so that attribution could not be verified, and the documented concurrent-DELETE behaviour is a consequence of soft deletion, not older. The sentence now states only what the repository supports ([`QuotesApi/README.md#L28`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/1e52418239f924c2db778aed342b9cd1918d2418/QuotesApi/README.md#L28)).

## Existing tests (no gap found, none added)
Author/text boundaries 1, 200/1000, 201/1001 and after trimming; null, empty and whitespace input; both errors reported together; `Text` setter is private init-only; no public constructors; `Delete` and repeated `Delete`; `IsDeleted` hidden from reads, pagination and collections; migration keeps existing quotes.

## Actual test results (local, Release, targeted)
```
dotnet test Quotes.Tests.Unit --configuration Release --filter "FullyQualifiedName~QuoteTests|FullyQualifiedName~ResultTests"
Passed!  - Failed: 0, Passed: 31, Skipped: 0, Total: 31, Duration: 126 ms

dotnet test Quotes.Tests.Integration --configuration Release --filter "FullyQualifiedName~QuoteApiTests|FullyQualifiedName~QuoteMigrationTests"
Passed!  - Failed: 0, Passed: 16, Skipped: 0, Total: 16, Duration: 5 s
```
The full suite was not re-run: this piece changes only documentation. No CI result is claimed.
