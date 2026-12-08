using FluentAssertions;
using QuotesApi.Models;
using QuotesApi.Services;
using Xunit;

namespace QuotesApi.Tests.Domain;

public sealed class RefreshTokenTests
{
    private static readonly DateTimeOffset Now = new(2026, 4, 5, 6, 7, 8, TimeSpan.Zero);
    private static readonly DateTimeOffset Expiry = Now.AddDays(7);

    [Fact]
    public void StartFamily_CreatesAnActiveTokenInANewFamily()
    {
        var first = RefreshToken.StartFamily(1, "hash-1", Expiry);
        var second = RefreshToken.StartFamily(1, "hash-2", Expiry);

        first.IsActive(Now).Should().BeTrue();
        first.IsRevoked.Should().BeFalse();
        first.WasReplaced.Should().BeFalse();
        first.FamilyId.Should().NotBe(Guid.Empty).And.NotBe(second.FamilyId);
    }

    [Fact]
    public void StartFamily_RequiresAHash()
    {
        var create = () => RefreshToken.StartFamily(1, " ", Expiry);

        create.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Expiry_IsExclusive()
    {
        var token = RefreshToken.StartFamily(1, "hash", Expiry);

        token.IsActive(Expiry.AddTicks(-1)).Should().BeTrue();
        token.IsExpired(Expiry).Should().BeTrue();
        token.IsActive(Expiry).Should().BeFalse();
    }

    [Fact]
    public void Rotate_RevokesTheTokenAndLinksASuccessorInTheSameFamily()
    {
        var token = RefreshToken.StartFamily(1, "hash-1", Expiry);

        var next = token.Rotate("hash-2", Now, Now.AddDays(7));

        token.RevokedAt.Should().Be(Now);
        token.ReplacedByToken.Should().Be("hash-2");
        token.WasReplaced.Should().BeTrue();
        next.Token.Should().Be("hash-2");
        next.FamilyId.Should().Be(token.FamilyId);
        next.UserId.Should().Be(1);
        next.IsActive(Now).Should().BeTrue();
    }

    [Fact]
    public void Rotate_IsRefusedForRevokedOrExpiredTokens()
    {
        var revoked = RefreshToken.StartFamily(1, "hash-1", Expiry);
        revoked.Revoke(Now);
        var expired = RefreshToken.StartFamily(1, "hash-2", Expiry);

        ((Action)(() => revoked.Rotate("x", Now, Expiry))).Should().Throw<InvalidOperationException>();
        ((Action)(() => expired.Rotate("y", Expiry, Expiry.AddDays(7)))).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Revoke_KeepsTheOriginalTimestampAndReplacementLink()
    {
        var token = RefreshToken.StartFamily(1, "hash-1", Expiry);
        token.Rotate("hash-2", Now, Expiry);

        token.Revoke(Now.AddHours(1)).Should().BeFalse();

        token.RevokedAt.Should().Be(Now);
        token.ReplacedByToken.Should().Be("hash-2");
    }

    [Fact]
    public void HashRefreshToken_IsSha256AsUppercaseHex()
    {
        // Known SHA-256 of "abc".
        TokenService.HashRefreshToken("abc").Should()
            .Be("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD");
    }
}
