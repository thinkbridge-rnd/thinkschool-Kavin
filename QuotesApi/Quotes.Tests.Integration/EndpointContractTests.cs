using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.Integration;

// Response contracts that had no direct test before Day 3 piece 6: the pagination
// ValidationProblemDetails of GET /api/quotes, 404 for an id that never existed, and
// the ValidationProblemDetails of POST /api/auth/logout. Each test has its own host.
public sealed class EndpointContractTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("page=0")]
    [InlineData("size=0")]
    [InlineData("size=101")]
    [InlineData("page=-1&size=10")]
    [InlineData("page=2147483647&size=100")] // the offset would overflow int
    public async Task GetQuotes_InvalidPagination_Returns400ValidationProblemDetails(string query)
    {
        // Arrange
        await using var factory = new QuotesApiFactory();
        using var client = factory.CreateClient();

        // Act
        using var response = await client.GetAsync($"/api/quotes?{query}", Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(Ct);
        problem!.Status.Should().Be(400);
        problem.Title.Should().Be("One or more validation errors occurred.");
        problem.Errors.Should().ContainKey("pagination")
            .WhoseValue.Should().Equal("Invalid page or size. Size must be between 1 and 100.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("?page=1&size=1")]
    [InlineData("?page=1&size=100")]
    public async Task GetQuotes_ValidPaginationBoundaries_Returns200(string query)
    {
        // Arrange
        await using var factory = new QuotesApiFactory();
        using var client = factory.CreateClient();

        // Act
        using var response = await client.GetAsync($"/api/quotes{query}", Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<List<QuoteResponse>>(Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task GetQuoteById_IdThatNeverExisted_Returns404()
    {
        // Arrange
        await using var factory = new QuotesApiFactory();
        using var client = factory.CreateClient();

        // Act
        using var response = await client.GetAsync("/api/quotes/12345", Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Logout_MissingRefreshToken_Returns400ValidationProblemDetails()
    {
        // Arrange
        await using var factory = new QuotesApiFactory();
        using var client = factory.CreateClient();

        // Act
        using var response = await client.PostAsJsonAsync("/api/auth/logout", new RefreshTokenRequest(null), Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(Ct);
        problem!.Errors.Should().ContainKey("refresh_token")
            .WhoseValue.Should().Equal("Refresh token is required.");
    }
}
