using System.Net;
using Xunit;

namespace Quotes.Tests.Integration;

// GET /health is a liveness probe for the container: anonymous, 200 "Healthy", and it must
// not use the database.
public sealed class HealthEndpointTests : IDisposable
{
    private readonly QuotesApiFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetHealth_WithoutToken_Returns200Healthy()
    {
        // Arrange
        using var client = _factory.CreateClient();

        // Act
        using var response = await client.GetAsync("/health", Ct);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task GetHealth_AfterStartup_SendsNoDatabaseCommand()
    {
        // Arrange: CreateClient starts the host, which applies migrations; count after that.
        using var client = _factory.CreateClient();
        _factory.DatabaseCommands.Reset();

        // Act
        using var response = await client.GetAsync("/health", Ct);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, _factory.DatabaseCommands.Count);
    }

    [Fact]
    public async Task HeadHealth_WithoutToken_Returns200()
    {
        // Arrange
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Head, "/health");

        // Act
        using var response = await client.SendAsync(request, Ct);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task Health_WithUnsupportedMethod_Returns405(string method)
    {
        // Arrange
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), "/health");

        // Act
        using var response = await client.SendAsync(request, Ct);

        // Assert
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    public void Dispose() => _factory.Dispose();
}
