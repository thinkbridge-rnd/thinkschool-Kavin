using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using QuotesApi.Data;
using QuotesApi.Middleware;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Integration;

public sealed class CancellationTests : IAsyncLifetime
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
    private readonly QuotesApiFactory _factory = new();
    private HttpClient? _client;

    private HttpClient Client => _client ?? throw new InvalidOperationException("InitializeAsync has not run.");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Logs in through the real POST /api/auth/login before each test. This runs
    // before any test arms the command interceptor, so the login's database
    // read can never be mistaken for the read a test is waiting for.
    public async ValueTask InitializeAsync()
    {
        var client = _factory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(15);
        _client = await _factory.AuthenticateAsync(client, Ct);
    }

    [Fact]
    public async Task GetCollection_CancellationReachesEfCore()
    {
        var collection = await CreateCollectionAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/collections/{collection.Id}");

        await CancelRequestAtNextDatabaseReadAsync(request);
    }

    [Fact]
    public async Task AddCollectionItem_CancellationReachesEfCoreBeforeWrite()
    {
        var collection = await CreateCollectionAsync();
        var quote = await CreateQuoteAsync();
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/collections/{collection.Id}/items")
        {
            Content = JsonContent.Create(new AddCollectionItemRequest(quote.Id))
        };

        await CancelRequestAtNextDatabaseReadAsync(request);

        var saved = await LoadCollectionAsync(collection.Id);
        Assert.Empty(saved.Items);
    }

    [Fact]
    public async Task CreateQuote_CancellationReachesEfCoreAndSavesNothing()
    {
        // Through QuoteCreationService and the repository: the token that reaches the
        // database command is the request's, and a cancelled create leaves no row.
        const string text = "Cancelled before it was saved.";
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new CreateQuoteRequest("Ada", text))
        };

        await CancelRequestAtNextDatabaseReadAsync(request);

        await using var scope = _factory.Services.CreateAsyncScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IQuoteRepository>().GetAllAsync(1, 100, Ct);
        Assert.DoesNotContain(saved, quote => quote.Text == text);
    }

    [Fact]
    public async Task GetQuotes_CancellationReachesEfCore()
    {
        await CreateQuoteAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes");

        await CancelRequestAtNextDatabaseReadAsync(request);
    }

    [Fact]
    public async Task ExceptionMiddleware_Returns499AndNoBodyForClientCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var context = new DefaultHttpContext();
        await using var body = new MemoryStream();
        context.RequestAborted = cancellation.Token;
        context.Response.Body = body;

        var middleware = new ExceptionMiddleware(
            _ => Task.FromException(new OperationCanceledException()),
            NullLogger<ExceptionMiddleware>.Instance);

        cancellation.Cancel();
        await middleware.InvokeAsync(context);

        Assert.Equal(499, context.Response.StatusCode);
        Assert.Equal(0, body.Length);
    }

    [Fact]
    public async Task ExceptionMiddleware_Returns500ForUnrelatedOperationCanceledException()
    {
        var context = new DefaultHttpContext();
        await using var body = new MemoryStream();
        context.Response.Body = body;

        var middleware = new ExceptionMiddleware(
            _ => Task.FromException(new OperationCanceledException("Internal operation timed out.")),
            NullLogger<ExceptionMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.Equal("application/problem+json", context.Response.ContentType);

        body.Position = 0;
        using var problem = await JsonDocument.ParseAsync(body, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status500InternalServerError, problem.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task Repositories_HonourAnAlreadyCancelledToken()
    {
        _ = Client;
        await using var scope = _factory.Services.CreateAsyncScope();
        var collections = scope.ServiceProvider.GetRequiredService<ICollectionRepository>();
        var quotes = scope.ServiceProvider.GetRequiredService<IQuoteRepository>();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => collections.GetByIdAsync(1, cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => quotes.GetAllAsync(1, 10, cancellation.Token));
    }

    // --- Collection endpoints: one read-boundary and one pre-commit-write-boundary test each ---

    [Fact]
    public async Task CreateCollection_CancellationReachesEfCoreBeforeCommitAndSavesNothing()
    {
        const string name = "Cancelled before commit";
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/collections")
        {
            Content = JsonContent.Create(new CreateCollectionRequest(name))
        };

        await CancelRequestAtNextDatabaseWriteAsync(request);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        Assert.False(await db.Collections.AnyAsync(c => c.Name == name, Ct));
    }

    [Fact]
    public async Task AddCollectionItem_CancellationReachesEfCoreBeforeCommitAndAddsNothing()
    {
        var collection = await CreateCollectionAsync();
        var quote = await CreateQuoteAsync();
        using var request = AddItemRequest(collection.Id, quote.Id);

        await CancelRequestAtNextDatabaseWriteAsync(request);

        Assert.Empty((await LoadCollectionAsync(collection.Id)).Items);
    }

    [Fact]
    public async Task DeleteCollectionItem_CancellationReachesEfCore()
    {
        var (collection, quote) = await CreateCollectionWithItemAsync();
        using var request = DeleteItemRequest(collection.Id, quote.Id);

        await CancelRequestAtNextDatabaseReadAsync(request);

        Assert.Single((await LoadCollectionAsync(collection.Id)).Items);
    }

    [Fact]
    public async Task DeleteCollectionItem_CancellationReachesEfCoreBeforeCommitAndKeepsTheItem()
    {
        var (collection, quote) = await CreateCollectionWithItemAsync();
        using var request = DeleteItemRequest(collection.Id, quote.Id);

        await CancelRequestAtNextDatabaseWriteAsync(request);

        var saved = await LoadCollectionAsync(collection.Id);
        Assert.Equal(quote.Id, Assert.Single(saved.Items).QuoteId);
    }

    [Fact]
    public async Task CollectionService_HonoursAnAlreadyCancelledTokenAndWritesNothing()
    {
        _ = Client;
        var collection = await CreateCollectionAsync();
        var quote = await CreateQuoteAsync();
        await using var scope = _factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ICollectionService>();
        var owner = new ClaimsPrincipal(new ClaimsIdentity());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.GetByIdAsync(collection.Id, cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.CreateAsync("Never saved", "internal:1", cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.AddItemAsync(collection.Id, quote.Id, owner, cancellation.Token));

        Assert.Empty((await LoadCollectionAsync(collection.Id)).Items);
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        Assert.False(await db.Collections.AnyAsync(c => c.Name == "Never saved", Ct));
    }

    private static HttpRequestMessage AddItemRequest(int collectionId, int quoteId) =>
        new(HttpMethod.Post, $"/api/collections/{collectionId}/items")
        {
            Content = JsonContent.Create(new AddCollectionItemRequest(quoteId))
        };

    private static HttpRequestMessage DeleteItemRequest(int collectionId, int quoteId) =>
        new(HttpMethod.Delete, $"/api/collections/{collectionId}/items/{quoteId}");

    private async Task<(CollectionResponse Collection, QuoteResponse Quote)> CreateCollectionWithItemAsync()
    {
        var collection = await CreateCollectionAsync();
        var quote = await CreateQuoteAsync();
        using var request = AddItemRequest(collection.Id, quote.Id);
        using var response = await Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (collection, quote);
    }

    private Task CancelRequestAtNextDatabaseReadAsync(HttpRequestMessage request) =>
        CancelRequestAtDatabaseCommandAsync(request, writesOnly: false);

    // The pre-commit boundary: the request is held at its first INSERT/UPDATE/DELETE, which EF Core
    // runs inside the SaveChanges transaction, so the transaction has not committed yet.
    private Task CancelRequestAtNextDatabaseWriteAsync(HttpRequestMessage request) =>
        CancelRequestAtDatabaseCommandAsync(request, writesOnly: true);

    private async Task CancelRequestAtDatabaseCommandAsync(HttpRequestMessage request, bool writesOnly)
    {
        var interceptor = _factory.CommandCancellation;
        interceptor.Arm(writesOnly);
        using var cancellation = new CancellationTokenSource(TestTimeout + TestTimeout);
        var responseTask = Client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellation.Token);

        try
        {
            await interceptor.Started.WaitAsync(TestTimeout, Ct);
            Assert.True(interceptor.ObservedToken.CanBeCanceled);
            if (writesOnly)
                Assert.Matches(@"^\s*(INSERT|UPDATE|DELETE)[ (]", interceptor.ObservedCommandText.ToUpperInvariant());

            cancellation.Cancel();
            await interceptor.CancellationObserved.WaitAsync(TestTimeout, Ct);

            Assert.True(interceptor.ObservedToken.IsCancellationRequested);
            Assert.False(interceptor.Completed.IsCompleted);
        }
        finally
        {
            cancellation.Cancel();
            interceptor.Disarm();
            // If the token never reached EF Core, the interceptor is still waiting.
            // Release it so the server request ends and the SQLite file can be deleted.
            interceptor.Continue();
            try
            {
                using var response = await responseTask.WaitAsync(TestTimeout);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
        }
    }

    private async Task<CollectionResponse> CreateCollectionAsync()
    {
        using var response = await Client.PostAsJsonAsync(
            "/api/collections",
            new CreateCollectionRequest("Favorite quotes"),
            Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Assert.IsType<CollectionResponse>(
            await response.Content.ReadFromJsonAsync<CollectionResponse>(Ct));
    }

    private async Task<QuoteResponse> CreateQuoteAsync()
    {
        using var response = await Client.PostAsJsonAsync(
            "/api/quotes",
            new CreateQuoteRequest("Ada", "A quote for cancellation testing."),
            Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Assert.IsType<QuoteResponse>(await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct));
    }

    private async Task<Collection> LoadCollectionAsync(int id)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ICollectionRepository>();
        return Assert.IsType<Collection>(await repository.GetByIdAsync(id, Ct));
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        await _factory.DisposeAsync();
    }
}
