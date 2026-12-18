using System.Net;
using System.Net.Http.Json;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.Integration;

// Regression guard: POST /api/quotes must write a quote with exactly ONE database command
// (the INSERT), and a rejected request must make none. The count is exact and
// deterministic, so no wall-clock threshold is involved. Measured on the code before
// QuoteCreationService was extracted, so it also proves the extraction added no round trip.
public sealed class QuoteCreateQueryCountTests : IAsyncLifetime
{
    private readonly QuotesApiFactory _factory = new();
    private HttpClient? _client;

    private HttpClient Client => _client ?? throw new InvalidOperationException("InitializeAsync has not run.");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _client = await _factory.CreateAuthenticatedClientAsync(Ct);

    [Fact]
    public async Task PostQuote_ValidRequest_UsesExactlyOneDatabaseCommand()
    {
        // Arrange: login and setup are done, so only the request under test is counted.
        _factory.DatabaseCommands.Reset();

        // Act
        using var response = await Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Author", "Some text."), Ct);

        // Assert
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var command = Assert.Single(_factory.DatabaseCommands.Commands);
        Assert.Contains("INSERT INTO \"Quotes\"", command);
    }

    [Fact]
    public async Task PostQuote_InvalidRequest_UsesNoDatabaseCommand()
    {
        // Arrange
        _factory.DatabaseCommands.Reset();

        // Act
        using var response = await Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest(" ", null), Ct);

        // Assert: validation fails before anything is written.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _factory.DatabaseCommands.Count);
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _factory.Dispose();
        return ValueTask.CompletedTask;
    }
}
