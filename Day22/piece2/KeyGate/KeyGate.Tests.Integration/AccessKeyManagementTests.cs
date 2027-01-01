using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using KeyGate.Access.Domain;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace KeyGate.Tests.Integration;

public sealed class AccessKeyManagementTests : IAsyncLifetime
{
    private readonly KeyGateApiFactory _factory = new();
    private readonly Guid _developer = Guid.NewGuid();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    private async Task<ApiClient> LoadClientAsync(Guid clientId) =>
        await _factory.WithDatabaseAsync(db => db.ApiClients
            .AsNoTracking()
            .Include(client => client.Keys)
            .SingleAsync(client => client.Id == clientId, TestContext.Current.CancellationToken));

    // ---- Create

    [Fact]
    public async Task CreateKey_Owner_Returns201WithTheRawKeyAndStoresOnlyItsHash()
    {
        using var developer = _factory.CreateClientFor(_developer);
        var registered = await AccessTestHelpers.RegisterClientAsync(developer);

        var response = await AccessTestHelpers.CreateKeyAsync(developer, registered.Id);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.CacheControl!.NoStore.Should().BeTrue("the only copy of the raw key must not be cached");
        var created = (await response.Content.ReadFromJsonAsync<KeyCreatedDto>(TestContext.Current.CancellationToken))!;
        created.ApiKey.Should().StartWith(ApiKeySecret.Prefix);

        var stored = (await LoadClientAsync(registered.Id)).Keys.Single();
        stored.Id.Should().Be(created.KeyId);
        stored.KeyHash.Should().Be(ApiKeySecret.Hash(created.ApiKey));
        stored.KeyHash.Should().NotContain(created.ApiKey);
    }

    [Fact]
    public async Task CreateKey_Owner_IncrementsThePersistedClientVersionEachTime()
    {
        using var developer = _factory.CreateClientFor(_developer);
        var registered = await AccessTestHelpers.RegisterClientAsync(developer);

        await AccessTestHelpers.CreateKeyOkAsync(developer, registered.Id);
        (await LoadClientAsync(registered.Id)).Version.Should().Be(1);

        await AccessTestHelpers.CreateKeyOkAsync(developer, registered.Id);
        (await LoadClientAsync(registered.Id)).Version.Should().Be(2);
    }

    [Fact]
    public async Task CreateKey_ByAnotherDeveloper_Returns404AndCreatesNothing()
    {
        using var owner = _factory.CreateClientFor(_developer);
        var registered = await AccessTestHelpers.RegisterClientAsync(owner);
        using var stranger = _factory.CreateClientFor(Guid.NewGuid());

        var response = await AccessTestHelpers.CreateKeyAsync(stranger, registered.Id);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var client = await LoadClientAsync(registered.Id);
        client.Keys.Should().BeEmpty();
        client.Version.Should().Be(0);
    }

    [Fact]
    public async Task CreateKey_UnknownClient_Returns404WithTheSameShapeAsANonOwner()
    {
        using var developer = _factory.CreateClientFor(_developer);

        var response = await AccessTestHelpers.CreateKeyAsync(developer, Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task CreateKey_FourthActiveKey_Returns409AndKeepsThreeKeys()
    {
        using var developer = _factory.CreateClientFor(_developer);
        var registered = await AccessTestHelpers.RegisterClientAsync(developer);
        for (var i = 0; i < ApiClient.MaxActiveKeys; i++)
        {
            await AccessTestHelpers.CreateKeyOkAsync(developer, registered.Id);
        }

        var response = await AccessTestHelpers.CreateKeyAsync(developer, registered.Id);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var client = await LoadClientAsync(registered.Id);
        client.Keys.Should().HaveCount(3);
        client.Version.Should().Be(3);
    }

    [Fact]
    public async Task CreateKey_WhenEarlierKeysHaveExpired_Succeeds()
    {
        using var developer = _factory.CreateClientFor(_developer);
        var registered = await AccessTestHelpers.RegisterClientAsync(developer);
        var expiry = _factory.Clock.UtcNow.AddHours(1);
        for (var i = 0; i < ApiClient.MaxActiveKeys; i++)
        {
            await AccessTestHelpers.CreateKeyOkAsync(developer, registered.Id, expiry);
        }

        _factory.Clock.Advance(TimeSpan.FromHours(1));
        var response = await AccessTestHelpers.CreateKeyAsync(developer, registered.Id);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task CreateKey_AfterRevokingOneOfThree_Succeeds()
    {
        using var developer = _factory.CreateClientFor(_developer);
        var registered = await AccessTestHelpers.RegisterClientAsync(developer);
        var first = await AccessTestHelpers.CreateKeyOkAsync(developer, registered.Id);
        await AccessTestHelpers.CreateKeyOkAsync(developer, registered.Id);
        await AccessTestHelpers.CreateKeyOkAsync(developer, registered.Id);
        await AccessTestHelpers.RevokeKeyAsync(developer, registered.Id, first.KeyId);

        var response = await AccessTestHelpers.CreateKeyAsync(developer, registered.Id);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task CreateKey_ExpiryNotInTheFuture_Returns400AndCreatesNothing()
    {
        using var developer = _factory.CreateClientFor(_developer);
        var registered = await AccessTestHelpers.RegisterClientAsync(developer);

        var response = await AccessTestHelpers.CreateKeyAsync(developer, registered.Id, _factory.Clock.UtcNow);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await LoadClientAsync(registered.Id)).Keys.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateKey_DatabaseUnavailable_Returns503()
    {
        using var developer = _factory.CreateClientFor(_developer);
        var registered = await AccessTestHelpers.RegisterClientAsync(developer);
        _factory.DatabaseFailure.Enabled = true;

        var response = await AccessTestHelpers.CreateKeyAsync(developer, registered.Id);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    // ---- Revoke

    [Fact]
    public async Task RevokeKey_Owner_Returns204AndPersistsTheRevocationWithANewVersion()
    {
        using var developer = _factory.CreateClientFor(_developer);
        var registered = await AccessTestHelpers.RegisterClientAsync(developer);
        var key = await AccessTestHelpers.CreateKeyOkAsync(developer, registered.Id);
        _factory.Clock.Advance(TimeSpan.FromMinutes(5));

        var response = await AccessTestHelpers.RevokeKeyAsync(developer, registered.Id, key.KeyId);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var client = await LoadClientAsync(registered.Id);
        client.Keys.Single().RevokedAtUtc.Should().Be(_factory.Clock.UtcNow);
        client.Version.Should().Be(2);
    }

    [Fact]
    public async Task RevokeKey_CalledTwice_Returns204BothTimesAndKeepsTheFirstRevocation()
    {
        using var developer = _factory.CreateClientFor(_developer);
        var registered = await AccessTestHelpers.RegisterClientAsync(developer);
        var key = await AccessTestHelpers.CreateKeyOkAsync(developer, registered.Id);
        await AccessTestHelpers.RevokeKeyAsync(developer, registered.Id, key.KeyId);
        var firstRevocation = (await LoadClientAsync(registered.Id)).Keys.Single().RevokedAtUtc;
        _factory.Clock.Advance(TimeSpan.FromHours(1));

        var second = await AccessTestHelpers.RevokeKeyAsync(developer, registered.Id, key.KeyId);

        second.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var client = await LoadClientAsync(registered.Id);
        client.Keys.Single().RevokedAtUtc.Should().Be(firstRevocation);
        client.Version.Should().Be(2);
    }

    [Fact]
    public async Task RevokeKey_ByAnotherDeveloper_Returns404AndTheKeyStaysValid()
    {
        using var owner = _factory.CreateClientFor(_developer);
        var registered = await AccessTestHelpers.RegisterClientAsync(owner);
        var key = await AccessTestHelpers.CreateKeyOkAsync(owner, registered.Id);
        using var stranger = _factory.CreateClientFor(Guid.NewGuid());

        var response = await AccessTestHelpers.RevokeKeyAsync(stranger, registered.Id, key.KeyId);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var anonymous = _factory.CreateClient();
        (await AccessTestHelpers.ValidateKeyAsync(anonymous, key.ApiKey)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task RevokeKey_UnknownKey_Returns404()
    {
        using var developer = _factory.CreateClientFor(_developer);
        var registered = await AccessTestHelpers.RegisterClientAsync(developer);

        var response = await AccessTestHelpers.RevokeKeyAsync(developer, registered.Id, Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task RevokeKey_UnknownClient_Returns404()
    {
        using var developer = _factory.CreateClientFor(_developer);

        var response = await AccessTestHelpers.RevokeKeyAsync(developer, Guid.NewGuid(), Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
