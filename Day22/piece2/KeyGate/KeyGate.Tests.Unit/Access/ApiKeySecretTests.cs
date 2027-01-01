using System.Buffers.Text;
using FluentAssertions;
using KeyGate.Access.Domain;
using Xunit;

namespace KeyGate.Tests.Unit.Access;

public class ApiKeySecretTests
{
    [Fact]
    public void Generate_Always_ReturnsPrefixedKeyCarrying256BitsOfRandomness()
    {
        var key = ApiKeySecret.Generate();

        key.Should().StartWith(ApiKeySecret.Prefix);
        var randomPart = key[ApiKeySecret.Prefix.Length..];
        Base64Url.DecodeFromChars(randomPart).Should().HaveCount(32);
    }

    [Fact]
    public void Generate_CalledManyTimes_ReturnsDistinctKeys()
    {
        var keys = Enumerable.Range(0, 1000).Select(_ => ApiKeySecret.Generate()).ToList();

        keys.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Hash_KnownInput_ReturnsTheStandardSha256Value()
    {
        // SHA-256("abc") from FIPS 180-2, lowercase hex.
        ApiKeySecret.Hash("abc").Should().Be("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    }

    [Fact]
    public void Hash_SameInputTwice_ReturnsTheSameValue()
    {
        ApiKeySecret.Hash("kg_example").Should().Be(ApiKeySecret.Hash("kg_example"));
    }

    [Fact]
    public void Hash_DifferentInputs_ReturnDifferentValues()
    {
        ApiKeySecret.Hash("kg_a").Should().NotBe(ApiKeySecret.Hash("kg_b"));
    }

    [Fact]
    public void Hash_GeneratedKey_Returns64LowercaseHexCharactersThatDoNotContainTheKey()
    {
        var key = ApiKeySecret.Generate();

        var hash = ApiKeySecret.Hash(key);

        hash.Should().MatchRegex("^[0-9a-f]{64}$");
        hash.Should().NotContain(key);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Hash_NullOrEmptyKey_Throws(string? rawKey)
    {
        var act = () => ApiKeySecret.Hash(rawKey!);

        act.Should().Throw<ArgumentException>();
    }
}
