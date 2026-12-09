using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using NSubstitute;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.Services;

// JwtLifetimeValidator: the lifetime rules both JwtBearer schemes use, with the
// current time taken from IClock. Rules, in order: an expiry is required; nbf must
// not be after exp; nbf must not be later than now + skew; exp must be later than
// now - skew (exclusive). The clock is a substitute returning a fixed instant.
public sealed class JwtLifetimeValidatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 4, 5, 6, 7, 8, TimeSpan.Zero);

    [Fact]
    public void Validate_TokenWithinItsLifetime_ReturnsTrue()
    {
        // Arrange
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);
        var parameters = new TokenValidationParameters { ClockSkew = TimeSpan.Zero };

        // Act
        var valid = JwtLifetimeValidator.Validate(
            Now.UtcDateTime.AddMinutes(-1), Now.UtcDateTime.AddMinutes(14), parameters, clock);

        // Assert
        valid.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Validate_NoExpiry_ThrowsNoExpirationWithoutReadingTheClock(bool hasNotBefore)
    {
        // Arrange
        var clock = Substitute.For<IClock>();
        var parameters = new TokenValidationParameters { ClockSkew = TimeSpan.Zero };
        DateTime? notBefore = hasNotBefore ? Now.UtcDateTime : null;

        // Act
        var act = () => JwtLifetimeValidator.Validate(notBefore, expires: null, parameters, clock);

        // Assert
        act.Should().Throw<SecurityTokenNoExpirationException>().WithMessage("The token has no expiration time.");
        _ = clock.DidNotReceive().UtcNow;
    }

    [Fact]
    public void Validate_NotBeforeAfterExpiry_ThrowsInvalidLifetimeWithBothTimes()
    {
        // Arrange
        var clock = Substitute.For<IClock>();
        var parameters = new TokenValidationParameters { ClockSkew = TimeSpan.Zero };
        var notBefore = Now.UtcDateTime.AddMinutes(10);
        var expires = Now.UtcDateTime.AddMinutes(5);

        // Act
        var act = () => JwtLifetimeValidator.Validate(notBefore, expires, parameters, clock);

        // Assert
        var exception = act.Should().Throw<SecurityTokenInvalidLifetimeException>().Which;
        exception.NotBefore.Should().Be(notBefore);
        exception.Expires.Should().Be(expires);
        _ = clock.DidNotReceive().UtcNow;
    }

    [Theory]
    [InlineData(0, 0, true)]       // valid from exactly now
    [InlineData(0, 1, false)]      // one second in the future, no skew
    [InlineData(120, 120, true)]   // at the edge of the allowed skew
    [InlineData(120, 121, false)]  // one second beyond the skew
    public void Validate_NotBeforeRelativeToNow_HonoursClockSkew(int skewSeconds, int notBeforeOffsetSeconds, bool expectedValid)
    {
        // Arrange
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);
        var parameters = new TokenValidationParameters { ClockSkew = TimeSpan.FromSeconds(skewSeconds) };
        var notBefore = Now.UtcDateTime.AddSeconds(notBeforeOffsetSeconds);
        var expires = Now.UtcDateTime.AddHours(1);

        // Act
        var act = () => JwtLifetimeValidator.Validate(notBefore, expires, parameters, clock);

        // Assert
        if (expectedValid)
            act.Should().NotThrow();
        else
            act.Should().Throw<SecurityTokenNotYetValidException>().Which.NotBefore.Should().Be(notBefore);
    }

    [Theory]
    [InlineData(0, 0L, false)]                     // exactly at expiry: rejected (exclusive)
    [InlineData(0, 1L, true)]                      // one tick before expiry: accepted
    [InlineData(120, -120L * TimeSpan.TicksPerSecond, false)] // expired exactly the skew ago
    [InlineData(120, -119L * TimeSpan.TicksPerSecond, true)]  // expired, but within the skew
    public void Validate_ExpiryRelativeToNow_IsExclusiveAndHonoursClockSkew(int skewSeconds, long expiresOffsetTicks, bool expectedValid)
    {
        // Arrange
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);
        var parameters = new TokenValidationParameters { ClockSkew = TimeSpan.FromSeconds(skewSeconds) };
        var expires = Now.UtcDateTime.AddTicks(expiresOffsetTicks);

        // Act
        var act = () => JwtLifetimeValidator.Validate(notBefore: null, expires, parameters, clock);

        // Assert
        if (expectedValid)
            act.Should().NotThrow();
        else
            act.Should().Throw<SecurityTokenExpiredException>().Which.Expires.Should().Be(expires);
    }

    [Theory]
    [InlineData(0, -1, "NotYetValid")]  // before the instant: not valid yet
    [InlineData(0, 0, "Expired")]       // at the instant: expiry is exclusive
    [InlineData(0, 1, "Expired")]       // after the instant
    [InlineData(120, 0, "Valid")]       // within the skew on both sides
    [InlineData(120, 121, "Expired")]   // beyond the skew after expiry
    public void Validate_NotBeforeEqualToExpiry_IsNotAStructuralErrorAndFollowsTheClockRules(
        int skewSeconds, int nowOffsetSeconds, string expected)
    {
        // Arrange: nbf == exp passes the "nbf after exp" check (strictly greater)
        var instant = Now.UtcDateTime;
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now.AddSeconds(nowOffsetSeconds));
        var parameters = new TokenValidationParameters { ClockSkew = TimeSpan.FromSeconds(skewSeconds) };

        // Act
        var act = () => JwtLifetimeValidator.Validate(instant, instant, parameters, clock);

        // Assert
        act.Should().NotThrow<SecurityTokenInvalidLifetimeException>();
        switch (expected)
        {
            case "Valid":
                act.Should().NotThrow();
                break;
            case "NotYetValid":
                act.Should().Throw<SecurityTokenNotYetValidException>();
                break;
            default:
                act.Should().Throw<SecurityTokenExpiredException>();
                break;
        }
    }

    [Fact]
    public void Validate_ClockMovesPastExpiry_RejectsATokenItAcceptedBefore()
    {
        // Arrange: the same token checked at two instants of the substituted clock
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now, Now.AddMinutes(15));
        var parameters = new TokenValidationParameters { ClockSkew = TimeSpan.Zero };
        var expires = Now.UtcDateTime.AddMinutes(15);

        // Act
        var firstCheck = () => JwtLifetimeValidator.Validate(Now.UtcDateTime, expires, parameters, clock);
        var secondCheck = () => JwtLifetimeValidator.Validate(Now.UtcDateTime, expires, parameters, clock);

        // Assert
        firstCheck.Should().NotThrow();
        secondCheck.Should().Throw<SecurityTokenExpiredException>();
        _ = clock.Received(2).UtcNow;
    }
}
