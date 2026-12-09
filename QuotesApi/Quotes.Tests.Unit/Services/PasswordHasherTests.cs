using FluentAssertions;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.Services;

// PasswordHasher's input validation: passwords are limited to 72 UTF-8 bytes
// (BCrypt's limit), and Hash/Verify reject missing or over-long passwords before
// doing any BCrypt work. Hashing itself (work factor 12, ~0.3 s per call) is
// covered once in Tests.Domain/UserTests and deliberately not repeated here.
public sealed class PasswordHasherTests
{
    [Theory]
    [InlineData("a", 72, true)]          // 72 one-byte characters
    [InlineData("a", 73, false)]
    [InlineData("é", 36, true)]          // 2 bytes each: 72 bytes
    [InlineData("é", 37, false)]         // 74 bytes, but only 37 characters
    [InlineData("€", 24, true)]          // 3 bytes each: 72 bytes
    [InlineData("€", 25, false)]
    [InlineData("😀", 18, true)]         // 4 bytes each (a surrogate pair): 72 bytes
    [InlineData("😀", 19, false)]
    [InlineData("a", 0, true)]           // empty: within the limit (Hash rejects it separately)
    public void IsWithinLengthLimit_PasswordOfGivenUtf8Size_ReturnsExpected(string unit, int repetitions, bool expected)
    {
        // Arrange
        var password = string.Concat(Enumerable.Repeat(unit, repetitions));

        // Act
        var withinLimit = PasswordHasher.IsWithinLengthLimit(password);

        // Assert
        withinLimit.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Hash_MissingPassword_ThrowsArgumentException(string? password)
    {
        // Arrange
        var input = password!;

        // Act
        var act = () => PasswordHasher.Hash(input);

        // Assert
        act.Should().Throw<ArgumentException>().WithParameterName("password");
    }

    [Fact]
    public void Hash_PasswordOver72Utf8Bytes_ThrowsBeforeHashing()
    {
        // Arrange: 37 characters, 74 bytes
        var password = new string('é', 37);

        // Act
        var act = () => PasswordHasher.Hash(password);

        // Assert
        act.Should().Throw<ArgumentException>()
            .WithParameterName("password")
            .WithMessage("Password must be 72 UTF-8 bytes or fewer.*");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Verify_MissingPassword_ThrowsArgumentException(string? password)
    {
        // Arrange
        const string anyHash = "$2a$12$abcdefghijklmnopqrstuuvwxyzABCDEFGHIJKLMNOPQRSTUVWX";

        // Act
        var act = () => PasswordHasher.Verify(password!, anyHash);

        // Assert
        act.Should().Throw<ArgumentException>().WithParameterName("password");
    }

    [Fact]
    public void Verify_PasswordOver72Utf8Bytes_ThrowsInsteadOfComparingATruncatedPassword()
    {
        // Arrange
        var password = new string('a', 73);
        const string anyHash = "$2a$12$abcdefghijklmnopqrstuuvwxyzABCDEFGHIJKLMNOPQRSTUVWX";

        // Act
        var act = () => PasswordHasher.Verify(password, anyHash);

        // Assert
        act.Should().Throw<ArgumentException>().WithMessage("Password must be 72 UTF-8 bytes or fewer.*");
    }
}
