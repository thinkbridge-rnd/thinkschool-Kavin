using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.SqlServer;

// Quote endpoints end to end on SQL Server: persistence, validation, authentication and
// ownership, with the database state checked after the request.
public sealed class SqlServerQuoteApiTests(SqlServerContainerFixture sqlServer) : IAsyncDisposable
{
    private readonly SqlServerApiFactory _factory = new(sqlServer);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreateQuote_ThenGetById_RoundTripsUnicodeTextThroughSqlServer()
    {
        // Arrange: non-Latin text is lost if a column were varchar instead of nvarchar
        using var client = await _factory.CreateAuthenticatedClientAsync("ada@example.test", Ct);
        var request = new CreateQuoteRequest("Thiruvalluvar", "கற்க கசடறக் கற்பவை — 学而时习之");

        // Act
        using var created = await client.PostAsJsonAsync("/api/quotes", request, Ct);
        var quote = await created.Content.ReadFromJsonAsync<QuoteResponse>(Ct);
        var fetched = await client.GetFromJsonAsync<QuoteResponse>($"/api/quotes/{quote!.Id}", Ct);

        // Assert
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        fetched!.Author.Should().Be(request.Author);
        fetched.Text.Should().Be(request.Text);
        var stored = await _factory.WithDbContextAsync(db => db.Quotes.SingleAsync(q => q.Id == quote.Id, Ct));
        stored.Text.Should().Be(request.Text);
        stored.OwnerId.Should().StartWith("internal:");
    }

    [Fact]
    public async Task CreateQuote_InvalidBody_Returns400ValidationProblemDetailsAndSavesNothing()
    {
        // Arrange
        using var client = await _factory.CreateAuthenticatedClientAsync("ada@example.test", Ct);

        // Act
        using var response = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("", ""), Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct);
        problem!.Errors.Keys.Should().Contain(["author", "text"]);
        (await _factory.WithDbContextAsync(db => db.Quotes.IgnoreQueryFilters().CountAsync(Ct))).Should().Be(0);
    }

    [Fact]
    public async Task CreateQuote_WithoutAccessToken_Returns401AndSavesNothing()
    {
        // Arrange
        using var client = _factory.CreateClient();

        // Act
        using var response = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "No token."), Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _factory.WithDbContextAsync(db => db.Quotes.IgnoreQueryFilters().CountAsync(Ct))).Should().Be(0);
    }

    [Fact]
    public async Task DeleteQuote_OwnedByAnotherUser_Returns403AndTheQuoteIsNotDeleted()
    {
        // Arrange
        using var owner = await _factory.CreateAuthenticatedClientAsync("owner@example.test", Ct);
        using var other = await _factory.CreateAuthenticatedClientAsync("other@example.test", Ct);
        using var created = await owner.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Mine."), Ct);
        var quote = await created.Content.ReadFromJsonAsync<QuoteResponse>(Ct);

        // Act
        using var response = await other.DeleteAsync($"/api/quotes/{quote!.Id}", Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var stored = await _factory.WithDbContextAsync(db =>
            db.Quotes.IgnoreQueryFilters().SingleAsync(q => q.Id == quote.Id, Ct));
        stored.IsDeleted.Should().BeFalse();
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();
}
