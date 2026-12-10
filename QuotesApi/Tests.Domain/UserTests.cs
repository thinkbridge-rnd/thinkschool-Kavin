using FluentAssertions;
using QuotesApi.Models;
using QuotesApi.Services;
using Xunit;

namespace QuotesApi.Tests.Domain;

public sealed class UserTests
{
    [Fact]
    public void Constructor_NormalizesEmail()
    {
        var user = new User("  Ada@Example.COM ", "hash");

        user.Email.Should().Be("ada@example.com");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_RequiresEmail(string? email)
    {
        var create = () => new User(email!, "hash");

        create.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_MissingPasswordHash_ThrowsForThePasswordHash(string? passwordHash)
    {
        // A user without a hash could never log in: BCrypt cannot verify against it.
        var create = () => new User("ada@example.com", passwordHash!);

        create.Should().Throw<ArgumentException>().WithParameterName("passwordHash");
    }

    [Fact]
    public void PasswordHasher_UsesWorkFactor12AndVerifiesOnlyTheRightPassword()
    {
        var hash = PasswordHasher.Hash("correct horse battery staple");

        hash.Should().MatchRegex(@"^\$2[aby]\$12\$", "the work factor is stored in the hash");
        PasswordHasher.Verify("correct horse battery staple", hash).Should().BeTrue();
        PasswordHasher.Verify("wrong password", hash).Should().BeFalse();
    }

    [Fact]
    public void PasswordHasher_RejectsPasswordsOver72Utf8Bytes()
    {
        // 25 characters, but "€" is 3 bytes in UTF-8, so 75 bytes.
        var hash = () => PasswordHasher.Hash(new string('€', 25));

        hash.Should().Throw<ArgumentException>().WithMessage("*72 UTF-8 bytes*");
        PasswordHasher.IsWithinLengthLimit(new string('€', 24)).Should().BeTrue();
    }
}
