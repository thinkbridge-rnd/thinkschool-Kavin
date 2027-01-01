using System.Reflection;
using FluentAssertions;
using KeyGate.Access.Domain;
using Xunit;

namespace KeyGate.Tests.Unit.Access;

public class ApiClientTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeClock _clock = new(Start);
    private readonly Guid _owner = Guid.NewGuid();

    private ApiClient NewClient() => ApiClient.Register(_owner, "Billing service", _clock.UtcNow);

    // ---- Register

    [Fact]
    public void Register_ValidInput_CreatesClientWithoutKeysAtVersionZero()
    {
        var client = NewClient();

        client.Id.Should().NotBeEmpty();
        client.OwnerId.Should().Be(_owner);
        client.Name.Should().Be("Billing service");
        client.CreatedAtUtc.Should().Be(Start);
        client.Keys.Should().BeEmpty();
        client.Version.Should().Be(0);
    }

    [Fact]
    public void Register_NameWithSurroundingSpaces_StoresTheTrimmedName()
    {
        var client = ApiClient.Register(_owner, "  Billing  ", _clock.UtcNow);

        client.Name.Should().Be("Billing");
    }

    [Fact]
    public void Register_EmptyOwnerId_Throws()
    {
        var act = () => ApiClient.Register(Guid.Empty, "Billing", _clock.UtcNow);

        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Register_BlankName_Throws(string? name)
    {
        var act = () => ApiClient.Register(_owner, name!, _clock.UtcNow);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Register_NameOfMaximumLength_Succeeds()
    {
        var name = new string('a', ApiClient.MaxNameLength);

        ApiClient.Register(_owner, name, _clock.UtcNow).Name.Should().HaveLength(ApiClient.MaxNameLength);
    }

    [Fact]
    public void Register_NameOneCharacterTooLong_Throws()
    {
        var name = new string('a', ApiClient.MaxNameLength + 1);

        var act = () => ApiClient.Register(_owner, name, _clock.UtcNow);

        act.Should().Throw<ArgumentException>();
    }

    // ---- AddKey: success and what is stored

    [Fact]
    public void AddKey_FirstKey_ReturnsTheRawKeyOnceAndIncrementsVersion()
    {
        var client = NewClient();

        var issued = client.AddKey(_owner, _clock.UtcNow);

        issued.RawKey.Should().StartWith(ApiKeySecret.Prefix);
        issued.KeyId.Should().Be(client.Keys.Single().Id);
        issued.ExpiresAtUtc.Should().BeNull();
        client.Version.Should().Be(1);
    }

    [Fact]
    public void AddKey_Always_StoresOnlyTheSha256HashAndNeverTheRawKey()
    {
        var client = NewClient();

        var issued = client.AddKey(_owner, _clock.UtcNow);

        var key = client.Keys.Single();
        key.KeyHash.Should().Be(ApiKeySecret.Hash(issued.RawKey));
        StringValuesOf(key).Should().NotContain(value => value.Contains(issued.RawKey, StringComparison.Ordinal));
        StringValuesOf(client).Should().NotContain(value => value.Contains(issued.RawKey, StringComparison.Ordinal));
    }

    [Fact]
    public void AddKey_TwoKeys_ProduceDifferentRawKeysAndHashes()
    {
        var client = NewClient();

        var first = client.AddKey(_owner, _clock.UtcNow);
        var second = client.AddKey(_owner, _clock.UtcNow);

        first.RawKey.Should().NotBe(second.RawKey);
        client.Keys.Select(key => key.KeyHash).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void AddKey_WithFutureExpiry_StoresTheExpiry()
    {
        var client = NewClient();
        var expiresAt = Start.AddDays(30);

        var issued = client.AddKey(_owner, _clock.UtcNow, expiresAt);

        issued.ExpiresAtUtc.Should().Be(expiresAt);
        client.Keys.Single().ExpiresAtUtc.Should().Be(expiresAt);
    }

    [Fact]
    public void IssuedApiKeyToString_Always_DoesNotRevealTheRawKey()
    {
        var issued = NewClient().AddKey(_owner, _clock.UtcNow);

        issued.ToString().Should().NotContain(issued.RawKey);
    }

    // ---- AddKey: failures

    [Fact]
    public void AddKey_ByDeveloperWhoIsNotTheOwner_ThrowsNotOwnerAndChangesNothing()
    {
        var client = NewClient();

        var act = () => client.AddKey(Guid.NewGuid(), _clock.UtcNow);

        act.Should().Throw<AccessDomainException>().Which.Code.Should().Be(AccessErrorCode.NotOwner);
        client.Keys.Should().BeEmpty();
        client.Version.Should().Be(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void AddKey_ExpiryNotAfterNow_ThrowsInvalidExpiryAndChangesNothing(int secondsFromNow)
    {
        var client = NewClient();

        var act = () => client.AddKey(_owner, _clock.UtcNow, Start.AddSeconds(secondsFromNow));

        act.Should().Throw<AccessDomainException>().Which.Code.Should().Be(AccessErrorCode.InvalidExpiry);
        client.Keys.Should().BeEmpty();
        client.Version.Should().Be(0);
    }

    // ---- The three-active-key limit

    [Fact]
    public void AddKey_ThreeActiveKeys_AllSucceed()
    {
        var client = NewClient();

        for (var i = 0; i < ApiClient.MaxActiveKeys; i++)
        {
            client.AddKey(_owner, _clock.UtcNow);
        }

        client.CountActiveKeys(_clock.UtcNow).Should().Be(3);
        client.Version.Should().Be(3);
    }

    [Fact]
    public void AddKey_FourthActiveKey_ThrowsLimitReachedAndKeepsKeysAndVersion()
    {
        var client = NewClient();
        for (var i = 0; i < ApiClient.MaxActiveKeys; i++)
        {
            client.AddKey(_owner, _clock.UtcNow);
        }

        var act = () => client.AddKey(_owner, _clock.UtcNow);

        act.Should().Throw<AccessDomainException>().Which.Code.Should().Be(AccessErrorCode.ApiKeyLimitReached);
        client.Keys.Should().HaveCount(3);
        client.Version.Should().Be(3);
    }

    [Fact]
    public void AddKey_AfterExpiredKeys_ExpiredKeysDoNotCountTowardTheLimit()
    {
        var client = NewClient();
        client.AddKey(_owner, _clock.UtcNow, Start.AddHours(1));
        client.AddKey(_owner, _clock.UtcNow, Start.AddHours(1));
        client.AddKey(_owner, _clock.UtcNow);
        _clock.Advance(TimeSpan.FromHours(2));

        // Two keys are now expired, so two more fit alongside the one that never expires.
        client.AddKey(_owner, _clock.UtcNow);
        client.AddKey(_owner, _clock.UtcNow);

        client.CountActiveKeys(_clock.UtcNow).Should().Be(3);
        client.Keys.Should().HaveCount(5);
        var act = () => client.AddKey(_owner, _clock.UtcNow);
        act.Should().Throw<AccessDomainException>().Which.Code.Should().Be(AccessErrorCode.ApiKeyLimitReached);
    }

    [Fact]
    public void AddKey_KeyExpiresExactlyNow_IsTreatedAsExpiredAndFreesASlot()
    {
        var client = NewClient();
        client.AddKey(_owner, _clock.UtcNow, Start.AddHours(1));
        client.AddKey(_owner, _clock.UtcNow);
        client.AddKey(_owner, _clock.UtcNow);

        _clock.Advance(TimeSpan.FromHours(1) - TimeSpan.FromTicks(1));
        var beforeExpiry = () => client.AddKey(_owner, _clock.UtcNow);
        beforeExpiry.Should().Throw<AccessDomainException>("the first key is still active one tick before its expiry");

        _clock.Advance(TimeSpan.FromTicks(1));
        var atExpiry = () => client.AddKey(_owner, _clock.UtcNow);
        atExpiry.Should().NotThrow("a key whose expiry instant is reached is expired");
    }

    [Fact]
    public void AddKey_AfterRevokingOne_RevokedKeyDoesNotCountTowardTheLimit()
    {
        var client = NewClient();
        var first = client.AddKey(_owner, _clock.UtcNow);
        client.AddKey(_owner, _clock.UtcNow);
        client.AddKey(_owner, _clock.UtcNow);
        client.RevokeKey(_owner, first.KeyId, _clock.UtcNow);

        var act = () => client.AddKey(_owner, _clock.UtcNow);

        act.Should().NotThrow();
        client.CountActiveKeys(_clock.UtcNow).Should().Be(3);
    }

    // ---- Revocation

    [Fact]
    public void RevokeKey_ActiveKey_MarksItRevokedAndIncrementsVersion()
    {
        var client = NewClient();
        var issued = client.AddKey(_owner, _clock.UtcNow);
        _clock.Advance(TimeSpan.FromMinutes(5));

        client.RevokeKey(_owner, issued.KeyId, _clock.UtcNow);

        var key = client.Keys.Single();
        key.IsRevoked.Should().BeTrue();
        key.RevokedAtUtc.Should().Be(_clock.UtcNow);
        key.IsActiveAt(_clock.UtcNow).Should().BeFalse();
        client.Version.Should().Be(2);
    }

    [Fact]
    public void RevokeKey_AlreadyRevokedKey_IsPermanentAndChangesNeitherTimestampNorVersion()
    {
        var client = NewClient();
        var issued = client.AddKey(_owner, _clock.UtcNow);
        client.RevokeKey(_owner, issued.KeyId, _clock.UtcNow);
        var revokedAt = client.Keys.Single().RevokedAtUtc;
        var versionAfterFirstRevoke = client.Version;
        _clock.Advance(TimeSpan.FromHours(1));

        client.RevokeKey(_owner, issued.KeyId, _clock.UtcNow);

        client.Keys.Single().RevokedAtUtc.Should().Be(revokedAt);
        client.Keys.Single().IsActiveAt(_clock.UtcNow).Should().BeFalse();
        client.Version.Should().Be(versionAfterFirstRevoke);
    }

    [Fact]
    public void RevokeKey_UnknownKeyId_ThrowsNotFoundAndKeepsVersion()
    {
        var client = NewClient();
        client.AddKey(_owner, _clock.UtcNow);

        var act = () => client.RevokeKey(_owner, Guid.NewGuid(), _clock.UtcNow);

        act.Should().Throw<AccessDomainException>().Which.Code.Should().Be(AccessErrorCode.ApiKeyNotFound);
        client.Version.Should().Be(1);
    }

    [Fact]
    public void RevokeKey_ByDeveloperWhoIsNotTheOwner_ThrowsNotOwnerAndKeepsKeyActive()
    {
        var client = NewClient();
        var issued = client.AddKey(_owner, _clock.UtcNow);

        var act = () => client.RevokeKey(Guid.NewGuid(), issued.KeyId, _clock.UtcNow);

        act.Should().Throw<AccessDomainException>().Which.Code.Should().Be(AccessErrorCode.NotOwner);
        client.Keys.Single().IsRevoked.Should().BeFalse();
        client.Version.Should().Be(1);
    }

    [Fact]
    public void RevokeKey_ExpiredKey_IsRevokedAndIncrementsVersion()
    {
        var client = NewClient();
        var issued = client.AddKey(_owner, _clock.UtcNow, Start.AddHours(1));
        _clock.Advance(TimeSpan.FromHours(2));

        client.RevokeKey(_owner, issued.KeyId, _clock.UtcNow);

        client.Keys.Single().IsRevoked.Should().BeTrue();
        client.Version.Should().Be(2);
    }

    // ---- Version across a sequence of changes

    [Fact]
    public void Version_AfterAddsAndRevokes_CountsEachRealChangeExactlyOnce()
    {
        var client = NewClient();
        var first = client.AddKey(_owner, _clock.UtcNow);    // 1
        client.AddKey(_owner, _clock.UtcNow);                // 2
        client.RevokeKey(_owner, first.KeyId, _clock.UtcNow); // 3
        client.RevokeKey(_owner, first.KeyId, _clock.UtcNow); // no change

        client.Version.Should().Be(3);
    }

    // Collects the text of every string field and property, including private ones, to show
    // that the raw key is not kept anywhere on the object.
    private static IEnumerable<string> StringValuesOf(object instance)
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var type = instance.GetType();
        var fields = type.GetFields(all).Select(field => field.GetValue(instance));
        var properties = type.GetProperties(all)
            .Where(property => property.GetIndexParameters().Length == 0)
            .Select(property => property.GetValue(instance));

        return fields.Concat(properties).OfType<string>();
    }
}
