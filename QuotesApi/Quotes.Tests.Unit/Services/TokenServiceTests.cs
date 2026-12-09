using FluentAssertions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using NSubstitute;
using QuotesApi.Models;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.Services;

// TokenService: access-token timestamps come from IClock (never the system clock),
// lifetimes come from JwtOptions, and refresh tokens are 256-bit random values.
// The clock is a substitute returning fixed instants. Signature validation and the
// full JwtBearer pipeline are covered by the integration tests.
public sealed class TokenServiceTests
{
    // A fixed, non-secret 32-byte test key (bytes 0..31), Base64-encoded.
    private const string TestSigningKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    [Fact]
    public void CreateAccessToken_FixedClock_SetsIssuedAtNotBeforeAndExpiryFromTheClock()
    {
        // Arrange: whole seconds, because JWT times have second precision
        var now = new DateTimeOffset(2026, 4, 5, 6, 7, 8, TimeSpan.Zero);
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);
        var service = new TokenService(Options(accessTokenMinutes: 15), clock);

        // Act
        var token = new JsonWebToken(service.CreateAccessToken(UserWithId(7)));

        // Assert
        token.IssuedAt.Should().Be(now.UtcDateTime);
        token.ValidFrom.Should().Be(now.UtcDateTime);
        token.ValidTo.Should().Be(now.UtcDateTime.AddMinutes(15));
        _ = clock.Received(1).UtcNow;
    }

    [Fact]
    public void CreateAccessToken_ClockAdvancedBetweenCalls_EachTokenUsesTheTimeItWasIssued()
    {
        // Arrange
        var first = new DateTimeOffset(2026, 4, 5, 6, 0, 0, TimeSpan.Zero);
        var second = first.AddHours(3);
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(first, second);
        var service = new TokenService(Options(accessTokenMinutes: 15), clock);
        var user = UserWithId(7);

        // Act
        var early = new JsonWebToken(service.CreateAccessToken(user));
        var late = new JsonWebToken(service.CreateAccessToken(user));

        // Assert
        early.ValidTo.Should().Be(first.UtcDateTime.AddMinutes(15));
        late.ValidTo.Should().Be(second.UtcDateTime.AddMinutes(15));
    }

    [Fact]
    public void CreateAccessToken_User_ContainsTheExpectedClaimsAndHeader()
    {
        // Arrange
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(new DateTimeOffset(2026, 4, 5, 6, 7, 8, TimeSpan.Zero));
        var service = new TokenService(Options(accessTokenMinutes: 15), clock);

        // Act
        var token = new JsonWebToken(service.CreateAccessToken(UserWithId(7)));

        // Assert
        token.Alg.Should().Be("HS256");
        token.Issuer.Should().Be("QuotesApi");
        token.Audiences.Should().Equal("QuotesApi.Clients");
        token.Subject.Should().Be("7");
        token.GetClaim("email").Value.Should().Be("user7@example.test");
        token.GetClaim("permission").Value.Should().Be("quotes.edit");
        Guid.TryParse(token.Id, out _).Should().BeTrue("jti is a GUID");
    }

    [Fact]
    public void CreateAccessToken_CalledTwiceAtTheSameInstant_UsesADifferentTokenId()
    {
        // Arrange
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(new DateTimeOffset(2026, 4, 5, 6, 7, 8, TimeSpan.Zero));
        var service = new TokenService(Options(accessTokenMinutes: 15), clock);
        var user = UserWithId(7);

        // Act
        var first = new JsonWebToken(service.CreateAccessToken(user));
        var second = new JsonWebToken(service.CreateAccessToken(user));

        // Assert
        first.Id.Should().NotBe(second.Id);
    }

    [Theory]
    [InlineData(1, 60)]
    [InlineData(15, 900)]
    [InlineData(60, 3600)]
    public void AccessTokenLifetimeSeconds_ConfiguredMinutes_ReturnsSeconds(int minutes, int expectedSeconds)
    {
        // Arrange
        var service = new TokenService(Options(accessTokenMinutes: minutes), Substitute.For<IClock>());

        // Act
        var seconds = service.AccessTokenLifetimeSeconds;

        // Assert
        seconds.Should().Be(expectedSeconds);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(30)]
    public void RefreshTokenLifetime_ConfiguredDays_ReturnsThatManyDays(int days)
    {
        // Arrange
        var service = new TokenService(Options(refreshTokenDays: days), Substitute.For<IClock>());

        // Act
        var lifetime = service.RefreshTokenLifetime;

        // Assert
        lifetime.Should().Be(TimeSpan.FromDays(days));
    }

    [Fact]
    public void CreateRefreshToken_CalledTwice_Returns32RandomBytesAsDifferentBase64UrlStrings()
    {
        // Arrange
        var service = new TokenService(Options(), Substitute.For<IClock>());

        // Act
        var first = service.CreateRefreshToken();
        var second = service.CreateRefreshToken();

        // Assert
        first.Should().MatchRegex("^[A-Za-z0-9_-]{43}$", "Base64Url without padding");
        System.Buffers.Text.Base64Url.DecodeFromChars(first).Should().HaveCount(32);
        second.Should().NotBe(first);
    }

    // ---- Helpers (called explicitly in each Arrange section) ----

    private static IOptions<JwtOptions> Options(int accessTokenMinutes = 15, int refreshTokenDays = 7) =>
        Microsoft.Extensions.Options.Options.Create(new JwtOptions
        {
            Issuer = "QuotesApi",
            Audience = "QuotesApi.Clients",
            SigningKey = TestSigningKey,
            AccessTokenMinutes = accessTokenMinutes,
            RefreshTokenDays = refreshTokenDays
        });

    // Id is assigned by the database; set it as EF Core would when loading the user.
    private static User UserWithId(int id)
    {
        var user = new User($"user{id}@example.test", "not-a-real-hash");
        typeof(User).GetProperty(nameof(User.Id))!.SetValue(user, id);
        return user;
    }
}
