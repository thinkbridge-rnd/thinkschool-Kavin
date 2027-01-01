using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using KeyGate.Access.Domain;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace KeyGate.Tests.Integration;

public sealed class AccessKeyValidationTests : IAsyncLifetime
{
    private readonly KeyGateApiFactory _factory = new();
    private readonly Guid _developer = Guid.NewGuid();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    private async Task<(ClientDto Client, KeyCreatedDto Key)> ClientWithKeyAsync(DateTimeOffset? expiresAtUtc = null)
    {
        using var developer = _factory.CreateClientFor(_developer);
        var client = await AccessTestHelpers.RegisterClientAsync(developer);
        var key = await AccessTestHelpers.CreateKeyOkAsync(developer, client.Id, expiresAtUtc);
        return (client, key);
    }

    [Fact]
    public async Task Validate_ActiveKey_Returns200WithClientAndKeyIdsWithoutAnyLogin()
    {
        var (client, key) = await ClientWithKeyAsync();
        using var caller = _factory.CreateClient();

        var response = await AccessTestHelpers.ValidateKeyAsync(caller, key.ApiKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var body = (await response.Content.ReadFromJsonAsync<KeyValidatedDto>(TestContext.Current.CancellationToken))!;
        body.ClientId.Should().Be(client.Id);
        body.KeyId.Should().Be(key.KeyId);
    }

    [Fact]
    public async Task Validate_UnknownKey_Returns401()
    {
        await ClientWithKeyAsync();
        using var caller = _factory.CreateClient();

        var response = await AccessTestHelpers.ValidateKeyAsync(caller, ApiKeySecret.Generate());

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Validate_MissingKeyHeader_Returns401()
    {
        using var caller = _factory.CreateClient();

        var response = await AccessTestHelpers.ValidateKeyAsync(caller, apiKey: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Validate_ExpiredKey_Returns401()
    {
        var (_, key) = await ClientWithKeyAsync(_factory.Clock.UtcNow.AddHours(1));
        using var caller = _factory.CreateClient();
        (await AccessTestHelpers.ValidateKeyAsync(caller, key.ApiKey)).StatusCode.Should().Be(HttpStatusCode.OK);

        _factory.Clock.Advance(TimeSpan.FromHours(1));
        var response = await AccessTestHelpers.ValidateKeyAsync(caller, key.ApiKey);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Validate_RevokedKey_Returns401OnTheNextRequestBecauseNothingIsCached()
    {
        var (client, key) = await ClientWithKeyAsync();
        using var caller = _factory.CreateClient();
        (await AccessTestHelpers.ValidateKeyAsync(caller, key.ApiKey)).StatusCode.Should().Be(HttpStatusCode.OK);

        using var developer = _factory.CreateClientFor(_developer);
        await AccessTestHelpers.RevokeKeyAsync(developer, client.Id, key.KeyId);
        var response = await AccessTestHelpers.ValidateKeyAsync(caller, key.ApiKey);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Validate_UnknownExpiredAndRevokedKeys_ReceiveTheSameResponse()
    {
        var (client, revoked) = await ClientWithKeyAsync();
        using var developer = _factory.CreateClientFor(_developer);
        await AccessTestHelpers.RevokeKeyAsync(developer, client.Id, revoked.KeyId);
        var expiring = await AccessTestHelpers.CreateKeyOkAsync(developer, client.Id, _factory.Clock.UtcNow.AddMinutes(1));
        _factory.Clock.Advance(TimeSpan.FromMinutes(1));
        using var caller = _factory.CreateClient();

        var unknown = await ReadProblemAsync(await AccessTestHelpers.ValidateKeyAsync(caller, ApiKeySecret.Generate()));
        var expired = await ReadProblemAsync(await AccessTestHelpers.ValidateKeyAsync(caller, expiring.ApiKey));
        var revokedResult = await ReadProblemAsync(await AccessTestHelpers.ValidateKeyAsync(caller, revoked.ApiKey));

        unknown.Title.Should().NotBeNullOrEmpty();
        expired.Should().BeEquivalentTo(unknown);
        revokedResult.Should().BeEquivalentTo(unknown);
    }

    [Fact]
    public async Task Validate_DatabaseUnavailable_Returns503ForBothValidAndUnknownKeysAndRecoversAfterwards()
    {
        var (_, key) = await ClientWithKeyAsync();
        using var caller = _factory.CreateClient();
        _factory.DatabaseFailure.Enabled = true;

        var forValidKey = await AccessTestHelpers.ValidateKeyAsync(caller, key.ApiKey);
        var forUnknownKey = await AccessTestHelpers.ValidateKeyAsync(caller, ApiKeySecret.Generate());

        // Fail closed: a valid key is not accepted and an unknown key is not reported as
        // invalid, because the service cannot tell either way.
        forValidKey.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        forUnknownKey.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);

        _factory.DatabaseFailure.Enabled = false;
        (await AccessTestHelpers.ValidateKeyAsync(caller, key.ApiKey)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static async Task<ProblemDetails> ReadProblemAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var problem = (await response.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken))!;

        // Instance-specific fields would differ per request without revealing anything.
        return new ProblemDetails { Status = problem.Status, Title = problem.Title, Type = problem.Type };
    }
}
