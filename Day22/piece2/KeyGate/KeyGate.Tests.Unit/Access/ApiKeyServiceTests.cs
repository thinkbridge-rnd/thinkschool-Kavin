using FluentAssertions;
using KeyGate.Access.Application;
using KeyGate.Access.Domain;
using Xunit;

namespace KeyGate.Tests.Unit.Access;

// These tests cover the decisions the application layer makes: how domain rules become
// failures, that a non-owner learns nothing, and that a key is only looked up by its hash.
public class ApiKeyServiceTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeClock _clock = new(Start);
    private readonly FakeApiClientRepository _repository = new();
    private readonly Guid _owner = Guid.NewGuid();
    private readonly ApiKeyService _service;

    public ApiKeyServiceTests()
    {
        _service = new ApiKeyService(_repository, _clock);
    }

    private ApiClient SeedClient()
    {
        var client = ApiClient.Register(_owner, "Billing", _clock.UtcNow);
        _repository.Seed(client);
        return client;
    }

    // ---- RegisterClient

    [Fact]
    public async Task RegisterClientAsync_ValidName_SavesClientOwnedByTheGivenDeveloper()
    {
        var result = await _service.RegisterClientAsync(_owner, "  Billing ", CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Value!.Name.Should().Be("Billing");
        result.Value.Version.Should().Be(0);
        _repository.SaveCount.Should().Be(1);
        (await _repository.FindByIdAsync(result.Value.Id, CancellationToken.None))!.OwnerId.Should().Be(_owner);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RegisterClientAsync_BlankName_ReturnsInvalidInputAndSavesNothing(string? name)
    {
        var result = await _service.RegisterClientAsync(_owner, name, CancellationToken.None);

        result.Failure.Should().Be(AccessFailure.InvalidInput);
        _repository.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task RegisterClientAsync_NameLongerThanTheLimit_ReturnsInvalidInput()
    {
        var result = await _service.RegisterClientAsync(
            _owner, new string('a', ApiClient.MaxNameLength + 1), CancellationToken.None);

        result.Failure.Should().Be(AccessFailure.InvalidInput);
    }

    // ---- CreateKey

    [Fact]
    public async Task CreateKeyAsync_Owner_ReturnsTheIssuedKeyAndSaves()
    {
        var client = SeedClient();

        var result = await _service.CreateKeyAsync(_owner, client.Id, null, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Value!.RawKey.Should().StartWith(ApiKeySecret.Prefix);
        _repository.SaveCount.Should().Be(1);
        client.Version.Should().Be(1);
    }

    [Fact]
    public async Task CreateKeyAsync_UnknownClient_ReturnsNotFound()
    {
        var result = await _service.CreateKeyAsync(_owner, Guid.NewGuid(), null, CancellationToken.None);

        result.Failure.Should().Be(AccessFailure.NotFound);
    }

    [Fact]
    public async Task CreateKeyAsync_ClientOwnedByAnotherDeveloper_ReturnsNotFoundAndDoesNotSave()
    {
        var client = SeedClient();

        var result = await _service.CreateKeyAsync(Guid.NewGuid(), client.Id, null, CancellationToken.None);

        // Same answer as an unknown client, so a developer cannot tell that the id exists.
        result.Failure.Should().Be(AccessFailure.NotFound);
        _repository.SaveCount.Should().Be(0);
        client.Keys.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateKeyAsync_FourthActiveKey_ReturnsKeyLimitReachedAndDoesNotSave()
    {
        var client = SeedClient();
        for (var i = 0; i < ApiClient.MaxActiveKeys; i++)
        {
            client.AddKey(_owner, _clock.UtcNow);
        }

        var result = await _service.CreateKeyAsync(_owner, client.Id, null, CancellationToken.None);

        result.Failure.Should().Be(AccessFailure.KeyLimitReached);
        _repository.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task CreateKeyAsync_ExpiryInThePast_ReturnsInvalidInput()
    {
        var client = SeedClient();

        var result = await _service.CreateKeyAsync(_owner, client.Id, Start.AddMinutes(-1), CancellationToken.None);

        result.Failure.Should().Be(AccessFailure.InvalidInput);
    }

    [Fact]
    public async Task CreateKeyAsync_LosesTheConcurrencyRaceOnSave_ReturnsConcurrencyConflict()
    {
        var client = SeedClient();
        _repository.ExceptionOnSave = new ConcurrencyConflictException(new InvalidOperationException());

        var result = await _service.CreateKeyAsync(_owner, client.Id, null, CancellationToken.None);

        result.Failure.Should().Be(AccessFailure.ConcurrencyConflict);
    }

    // ---- RevokeKey

    [Fact]
    public async Task RevokeKeyAsync_Owner_RevokesAndSaves()
    {
        var client = SeedClient();
        var issued = client.AddKey(_owner, _clock.UtcNow);

        var failure = await _service.RevokeKeyAsync(_owner, client.Id, issued.KeyId, CancellationToken.None);

        failure.Should().BeNull();
        client.Keys.Single().IsRevoked.Should().BeTrue();
        _repository.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task RevokeKeyAsync_AnotherDeveloper_ReturnsNotFoundAndKeepsTheKeyActive()
    {
        var client = SeedClient();
        var issued = client.AddKey(_owner, _clock.UtcNow);

        var failure = await _service.RevokeKeyAsync(Guid.NewGuid(), client.Id, issued.KeyId, CancellationToken.None);

        failure.Should().Be(AccessFailure.NotFound);
        client.Keys.Single().IsRevoked.Should().BeFalse();
        _repository.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task RevokeKeyAsync_UnknownKey_ReturnsNotFound()
    {
        var client = SeedClient();

        var failure = await _service.RevokeKeyAsync(_owner, client.Id, Guid.NewGuid(), CancellationToken.None);

        failure.Should().Be(AccessFailure.NotFound);
    }

    [Fact]
    public async Task RevokeKeyAsync_LosesTheConcurrencyRaceOnSave_ReturnsConcurrencyConflict()
    {
        var client = SeedClient();
        var issued = client.AddKey(_owner, _clock.UtcNow);
        _repository.ExceptionOnSave = new ConcurrencyConflictException(new InvalidOperationException());

        var failure = await _service.RevokeKeyAsync(_owner, client.Id, issued.KeyId, CancellationToken.None);

        failure.Should().Be(AccessFailure.ConcurrencyConflict);
    }

    // ---- ValidateKey

    [Fact]
    public async Task ValidateKeyAsync_ActiveKey_ReturnsClientAndKeyIds()
    {
        var client = SeedClient();
        var issued = client.AddKey(_owner, _clock.UtcNow);

        var validated = await _service.ValidateKeyAsync(issued.RawKey, CancellationToken.None);

        validated.Should().NotBeNull();
        validated!.ClientId.Should().Be(client.Id);
        validated.KeyId.Should().Be(issued.KeyId);
    }

    [Fact]
    public async Task ValidateKeyAsync_Always_LooksUpTheHashAndNeverTheRawKey()
    {
        var client = SeedClient();
        var issued = client.AddKey(_owner, _clock.UtcNow);

        await _service.ValidateKeyAsync(issued.RawKey, CancellationToken.None);

        _repository.LookedUpKeyHashes.Should().Equal(ApiKeySecret.Hash(issued.RawKey));
    }

    [Fact]
    public async Task ValidateKeyAsync_UnknownKey_ReturnsNull()
    {
        SeedClient().AddKey(_owner, _clock.UtcNow);

        var validated = await _service.ValidateKeyAsync(ApiKeySecret.Generate(), CancellationToken.None);

        validated.Should().BeNull();
    }

    [Fact]
    public async Task ValidateKeyAsync_ExpiredKey_ReturnsNull()
    {
        var issued = SeedClient().AddKey(_owner, _clock.UtcNow, Start.AddHours(1));
        _clock.Advance(TimeSpan.FromHours(1));

        var validated = await _service.ValidateKeyAsync(issued.RawKey, CancellationToken.None);

        validated.Should().BeNull();
    }

    [Fact]
    public async Task ValidateKeyAsync_RevokedKey_ReturnsNull()
    {
        var client = SeedClient();
        var issued = client.AddKey(_owner, _clock.UtcNow);
        client.RevokeKey(_owner, issued.KeyId, _clock.UtcNow);

        var validated = await _service.ValidateKeyAsync(issued.RawKey, CancellationToken.None);

        validated.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task ValidateKeyAsync_MissingKey_ReturnsNullWithoutTouchingTheRepository(string? rawKey)
    {
        var validated = await _service.ValidateKeyAsync(rawKey, CancellationToken.None);

        validated.Should().BeNull();
        _repository.LookedUpKeyHashes.Should().BeEmpty();
    }
}
