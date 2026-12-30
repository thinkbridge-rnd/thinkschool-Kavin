using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Messaging.Outbox;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.Integration;

// POST /api/quotes with the outbox switched on. The relay is not started (it needs a broker),
// so these tests see exactly what the request wrote. Outbox off is covered by
// QuoteCreateQueryCountTests, which runs the default configuration.
public sealed class QuoteCreateOutboxTests : IAsyncLifetime
{
    private readonly QuotesApiFactory _factory = new()
    {
        ConfigureServices = services => services.AddSingleton(new OutboxWriteSetting(true))
    };

    private HttpClient? _client;

    private HttpClient Client => _client ?? throw new InvalidOperationException("InitializeAsync has not run.");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _client = await _factory.CreateAuthenticatedClientAsync(Ct);

    [Fact]
    public async Task PostQuote_OutboxEnabled_UsesExactlyTheQuoteInsertAndTheOutboxInsert()
    {
        _factory.DatabaseCommands.Reset();

        using var response = await Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Author", "Some text."), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var commands = _factory.DatabaseCommands.Commands;
        Assert.Equal(2, commands.Count);
        Assert.Contains("INSERT INTO \"Quotes\"", commands[0]);
        Assert.Contains("INSERT INTO \"OutboxMessages\"", commands[1]);
    }

    [Fact]
    public async Task PostQuote_OutboxEnabled_SavesAPendingRowWhoseEventNamesTheNewQuote()
    {
        using var response = await Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Author", "Some text."), Ct);

        using var created = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var quoteId = created.RootElement.GetProperty("id").GetInt32();
        await using var scope = _factory.Services.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<QuoteDbContext>()
            .OutboxMessages.SingleAsync(Ct);

        Assert.Equal(quoteId, row.QuoteId);
        Assert.Null(row.ProcessedAt);
        Assert.Contains($"\"quoteId\":{quoteId}", row.Payload);
        Assert.Contains($"\"eventId\":\"{row.Id}\"", row.Payload);
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _factory.Dispose();
        return ValueTask.CompletedTask;
    }
}
