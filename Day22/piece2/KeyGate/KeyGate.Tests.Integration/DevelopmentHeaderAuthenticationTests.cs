using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KeyGate.Tests.Integration;

// The X-Developer-Id header scheme is a development convenience and must not exist anywhere
// else. These tests use the host's own authentication (no test scheme) in each environment.
public class DevelopmentHeaderAuthenticationTests
{
    private const string DevelopmentScheme = "KeyGateDevelopmentHeader";
    private const string Header = "X-Developer-Id";

    private static KeyGateApiFactory FactoryFor(string environment) =>
        new(useTestAuthentication: false, environment: environment);

    private static HttpClient ClientWith(KeyGateApiFactory factory, string? headerValue)
    {
        var client = factory.CreateClient();
        if (headerValue is not null)
        {
            client.DefaultRequestHeaders.Add(Header, headerValue);
        }

        return client;
    }

    [Fact]
    public async Task Development_WithDeveloperHeader_ManagementEndpointsWorkAndTheHeaderIsTheOwner()
    {
        await using var factory = FactoryFor("Development");
        var developer = Guid.NewGuid();
        using var client = ClientWith(factory, developer.ToString());

        var registered = await AccessTestHelpers.RegisterClientAsync(client);
        var key = await AccessTestHelpers.CreateKeyAsync(client, registered.Id);

        key.StatusCode.Should().Be(HttpStatusCode.Created);
        var owner = await factory.WithDatabaseAsync(async db =>
            (await db.ApiClients.AsNoTracking().SingleAsync(c => c.Id == registered.Id, TestContext.Current.CancellationToken)).OwnerId);
        owner.Should().Be(developer);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Development_WithoutAUsableHeader_Returns401(string? headerValue)
    {
        await using var factory = FactoryFor("Development");
        using var client = ClientWith(factory, headerValue);

        var response = await client.PostAsJsonAsync("/clients", new { name = "Billing" }, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Development_AnotherDevelopersHeader_StillCannotManageSomeoneElsesClient()
    {
        await using var factory = FactoryFor("Development");
        using var owner = ClientWith(factory, Guid.NewGuid().ToString());
        using var stranger = ClientWith(factory, Guid.NewGuid().ToString());
        var registered = await AccessTestHelpers.RegisterClientAsync(owner);

        var response = await AccessTestHelpers.CreateKeyAsync(stranger, registered.Id);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Testing")]
    public async Task NonDevelopment_WithDeveloperHeader_Returns401AndCreatesNothing(string environment)
    {
        await using var factory = FactoryFor(environment);
        using var client = ClientWith(factory, Guid.NewGuid().ToString());

        var response = await client.PostAsJsonAsync("/clients", new { name = "Billing" }, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var count = await factory.WithDatabaseAsync(db => db.ApiClients.CountAsync(TestContext.Current.CancellationToken));
        count.Should().Be(0);
    }

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Production", false)]
    [InlineData("Staging", false)]
    public async Task HeaderScheme_IsRegisteredOnlyInDevelopment(string environment, bool expectedRegistered)
    {
        await using var factory = FactoryFor(environment);
        var schemes = factory.Services.GetRequiredService<IAuthenticationSchemeProvider>();

        var scheme = await schemes.GetSchemeAsync(DevelopmentScheme);

        (scheme is not null).Should().Be(expectedRegistered);
    }

    [Fact]
    public async Task Production_KeyValidation_StillWorksWithoutAnyLogin()
    {
        // Closing the management endpoints must not close validation: the key is its credential.
        await using var factory = new KeyGateApiFactory();
        using var developer = factory.CreateClientFor(Guid.NewGuid());
        var registered = await AccessTestHelpers.RegisterClientAsync(developer);
        var key = await AccessTestHelpers.CreateKeyOkAsync(developer, registered.Id);
        using var anonymous = factory.CreateClient();

        var response = await AccessTestHelpers.ValidateKeyAsync(anonymous, key.ApiKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
