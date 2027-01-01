using System.Net;
using FluentAssertions;
using Xunit;

namespace KeyGate.Tests.Integration;

public class HealthEndpointTests
{
    [Fact]
    public async Task GetHealth_WhenHostIsRunning_ReturnsOkAndHealthy()
    {
        await using var factory = new KeyGateApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().Be("Healthy");
    }
}
