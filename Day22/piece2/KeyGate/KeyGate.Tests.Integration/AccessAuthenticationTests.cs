using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using KeyGate.Access.Domain;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace KeyGate.Tests.Integration;

// Who may manage a client: only the authenticated developer who owns it, and the developer
// id always comes from the identity, never from the request.
public sealed class AccessAuthenticationTests : IAsyncLifetime
{
    private const string AnyClientId = "00000000-0000-0000-0000-000000000001";
    private const string AnyKeyId = "00000000-0000-0000-0000-000000000002";

    private readonly KeyGateApiFactory _factory = new();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    [Theory]
    [InlineData("POST", "/clients")]
    [InlineData("POST", $"/clients/{AnyClientId}/keys")]
    [InlineData("DELETE", $"/clients/{AnyClientId}/keys/{AnyKeyId}")]
    public async Task ManagementEndpoint_WithoutIdentity_Returns401(string method, string path)
    {
        using var client = _factory.CreateClient();

        var response = await client.SendAsync(
            new HttpRequestMessage(new HttpMethod(method), path), TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(TestAuthHandler.NoClaim)]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task ManagementEndpoint_AuthenticatedWithoutUsableDeveloperId_Returns401AndCreatesNothing(string headerValue)
    {
        using var client = _factory.CreateClientWithHeader(headerValue);

        var response = await client.PostAsJsonAsync("/clients", new { name = "Billing" }, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var count = await _factory.WithDatabaseAsync(db => db.ApiClients.CountAsync(TestContext.Current.CancellationToken));
        count.Should().Be(0);
    }

    [Fact]
    public async Task ManagementEndpoint_WithTheHostsOwnAuthentication_Returns401EvenWithADeveloperHeader()
    {
        // The real host has no developer authentication yet, so it must stay closed and must
        // not trust a header that a client can set.
        await using var closedFactory = new KeyGateApiFactory(useTestAuthentication: false);
        using var client = closedFactory.CreateClientFor(Guid.NewGuid());

        var response = await client.PostAsJsonAsync("/clients", new { name = "Billing" }, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RegisterClient_ValidName_Returns201AndTheAuthenticatedDeveloperIsTheOwner()
    {
        var developer = Guid.NewGuid();
        using var client = _factory.CreateClientFor(developer);

        var response = await client.PostAsJsonAsync("/clients", new { name = "Billing service" }, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = (await response.Content.ReadFromJsonAsync<ClientDto>(TestContext.Current.CancellationToken))!;
        body.Name.Should().Be("Billing service");
        body.Version.Should().Be(0);
        response.Headers.Location!.ToString().Should().Be($"/clients/{body.Id}");
        var owner = await _factory.WithDatabaseAsync(
            async db => (await db.ApiClients.AsNoTracking().SingleAsync(c => c.Id == body.Id, TestContext.Current.CancellationToken)).OwnerId);
        owner.Should().Be(developer);
    }

    [Fact]
    public async Task RegisterClient_BodyNamesAnotherDeveloper_IgnoresItAndUsesTheAuthenticatedIdentity()
    {
        var developer = Guid.NewGuid();
        var someoneElse = Guid.NewGuid();
        using var client = _factory.CreateClientFor(developer);

        var response = await client.PostAsJsonAsync(
            "/clients",
            new { name = "Billing", developerId = someoneElse, ownerId = someoneElse },
            TestContext.Current.CancellationToken);

        var body = (await response.Content.ReadFromJsonAsync<ClientDto>(TestContext.Current.CancellationToken))!;
        var owner = await _factory.WithDatabaseAsync(
            async db => (await db.ApiClients.AsNoTracking().SingleAsync(c => c.Id == body.Id, TestContext.Current.CancellationToken)).OwnerId);
        owner.Should().Be(developer);

        using var other = _factory.CreateClientFor(someoneElse);
        var otherAttempt = await AccessTestHelpers.CreateKeyAsync(other, body.Id);
        otherAttempt.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RegisterClient_BlankName_Returns400(string name)
    {
        using var client = _factory.CreateClientFor(Guid.NewGuid());

        var response = await client.PostAsJsonAsync("/clients", new { name }, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task RegisterClient_NameOverTheLimit_Returns400()
    {
        using var client = _factory.CreateClientFor(Guid.NewGuid());

        var response = await client.PostAsJsonAsync(
            "/clients", new { name = new string('a', ApiClient.MaxNameLength + 1) }, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task RegisterClient_MissingName_Returns400()
    {
        using var client = _factory.CreateClientFor(Guid.NewGuid());

        var response = await client.PostAsJsonAsync("/clients", new { }, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
