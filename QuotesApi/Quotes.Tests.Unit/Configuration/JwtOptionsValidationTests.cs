using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using NSubstitute;
using QuotesApi.Models;
using QuotesApi.Extensions;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.Configuration;

// AddJwtOptions: the real binding and validation registration that Program uses, run
// against in-memory configuration. Reading IOptions<JwtOptions>.Value runs every rule.
public sealed class JwtOptionsValidationTests
{
    // Non-secret test keys: bytes 0..31 (exactly 256 bits) and bytes 0..30 (one short).
    private static readonly string Key32Bytes = KeyOfLength(32);
    private static readonly string Key31Bytes = KeyOfLength(31);
    private static readonly DateTimeOffset Now = new(2026, 4, 5, 6, 7, 8, TimeSpan.Zero);

    [Fact]
    public void AddJwtOptions_ValidSection_BindsEveryProperty()
    {
        // Arrange
        using var provider = BuildProvider(ValidSettings());

        // Act
        var options = provider.GetRequiredService<IOptions<JwtOptions>>().Value;

        // Assert
        options.Issuer.Should().Be("test-issuer");
        options.Audience.Should().Be("test-audience");
        options.SigningKey.Should().Be(Key32Bytes);
        options.AccessTokenMinutes.Should().Be(20);
        options.RefreshTokenDays.Should().Be(14);
        options.GetSigningKeyBytes().Should().HaveCount(JwtOptions.MinimumSigningKeyBytes);
    }

    [Fact]
    public void AddJwtOptions_LifetimesNotConfigured_UsesDefaultsOf15MinutesAnd7Days()
    {
        // Arrange
        var settings = ValidSettings();
        settings.Remove("Jwt:AccessTokenMinutes");
        settings.Remove("Jwt:RefreshTokenDays");
        using var provider = BuildProvider(settings);

        // Act
        var options = provider.GetRequiredService<IOptions<JwtOptions>>().Value;

        // Assert
        options.AccessTokenMinutes.Should().Be(15);
        options.RefreshTokenDays.Should().Be(7);
    }

    [Theory]
    [InlineData("Jwt:Issuer", null, "Jwt:Issuer is required.")]
    [InlineData("Jwt:Issuer", "   ", "Jwt:Issuer is required.")]
    [InlineData("Jwt:Audience", null, "Jwt:Audience is required.")]
    [InlineData("Jwt:Audience", "", "Jwt:Audience is required.")]
    [InlineData("Jwt:SigningKey", null, "Jwt:SigningKey is missing.")]
    [InlineData("Jwt:SigningKey", "", "Jwt:SigningKey is missing.")]
    [InlineData("Jwt:SigningKey", "   ", "Jwt:SigningKey is missing.")]
    [InlineData("Jwt:SigningKey", "not base64!", "Jwt:SigningKey must be Base64-encoded.")]
    public void AddJwtOptions_MissingOrMalformedRequiredValue_FailsWithTheSettingName(
        string key, string? value, string expectedFailure)
    {
        // Arrange
        var settings = ValidSettings();
        settings[key] = value;
        using var provider = BuildProvider(settings);

        // Act
        var act = () => provider.GetRequiredService<IOptions<JwtOptions>>().Value;

        // Assert
        act.Should().Throw<OptionsValidationException>()
            .Which.Failures.Should().ContainSingle(failure => failure.StartsWith(expectedFailure));
    }

    [Fact]
    public void AddJwtOptions_SigningKeyOneByteShortOf256Bits_FailsWithoutRevealingTheKey()
    {
        // Arrange
        var settings = ValidSettings();
        settings["Jwt:SigningKey"] = Key31Bytes;
        using var provider = BuildProvider(settings);

        // Act
        var act = () => provider.GetRequiredService<IOptions<JwtOptions>>().Value;

        // Assert
        var exception = act.Should().Throw<OptionsValidationException>().Which;
        exception.Failures.Should().ContainSingle()
            .Which.Should().Be("Jwt:SigningKey must decode to at least 32 bytes (256 bits).");
        exception.Message.Should().NotContain(Key31Bytes);
    }

    [Theory]
    [InlineData(32)] // the boundary: exactly 256 bits
    [InlineData(64)]
    public void AddJwtOptions_SigningKeyOfAtLeast256Bits_IsAccepted(int keyBytes)
    {
        // Arrange
        var settings = ValidSettings();
        settings["Jwt:SigningKey"] = KeyOfLength(keyBytes);
        using var provider = BuildProvider(settings);

        // Act
        var options = provider.GetRequiredService<IOptions<JwtOptions>>().Value;

        // Assert
        options.GetSigningKeyBytes().Should().HaveCount(keyBytes);
    }

    [Theory]
    [InlineData("Jwt:AccessTokenMinutes", "0", "Jwt:AccessTokenMinutes must be between 1 and 60.")]
    [InlineData("Jwt:AccessTokenMinutes", "-1", "Jwt:AccessTokenMinutes must be between 1 and 60.")]
    [InlineData("Jwt:AccessTokenMinutes", "61", "Jwt:AccessTokenMinutes must be between 1 and 60.")]
    [InlineData("Jwt:AccessTokenMinutes", "2147483647", "Jwt:AccessTokenMinutes must be between 1 and 60.")]
    [InlineData("Jwt:AccessTokenMinutes", "-2147483648", "Jwt:AccessTokenMinutes must be between 1 and 60.")]
    [InlineData("Jwt:RefreshTokenDays", "0", "Jwt:RefreshTokenDays must be between 1 and 90.")]
    [InlineData("Jwt:RefreshTokenDays", "-7", "Jwt:RefreshTokenDays must be between 1 and 90.")]
    [InlineData("Jwt:RefreshTokenDays", "91", "Jwt:RefreshTokenDays must be between 1 and 90.")]
    [InlineData("Jwt:RefreshTokenDays", "2147483647", "Jwt:RefreshTokenDays must be between 1 and 90.")]
    [InlineData("Jwt:RefreshTokenDays", "-2147483648", "Jwt:RefreshTokenDays must be between 1 and 90.")]
    public void AddJwtOptions_LifetimeOutOfRange_Fails(string key, string value, string expectedFailure)
    {
        // Arrange
        var settings = ValidSettings();
        settings[key] = value;
        using var provider = BuildProvider(settings);

        // Act
        var act = () => provider.GetRequiredService<IOptions<JwtOptions>>().Value;

        // Assert
        act.Should().Throw<OptionsValidationException>()
            .Which.Failures.Should().ContainSingle().Which.Should().Be(expectedFailure);
    }

    [Theory]
    [InlineData(1, 1)]   // lower boundaries
    [InlineData(60, 90)] // upper boundaries
    public void AddJwtOptions_LifetimesAtTheBoundaries_AreAcceptedAndUsableByTokenService(
        int accessTokenMinutes, int refreshTokenDays)
    {
        // Arrange
        var settings = ValidSettings();
        settings["Jwt:AccessTokenMinutes"] = accessTokenMinutes.ToString();
        settings["Jwt:RefreshTokenDays"] = refreshTokenDays.ToString();
        using var provider = BuildProvider(settings);

        // Act
        var service = provider.GetRequiredService<TokenService>();
        var token = new JsonWebToken(service.CreateAccessToken(new User("bounds@example.test", "not-a-real-hash")));

        // Assert
        service.AccessTokenLifetimeSeconds.Should().Be(accessTokenMinutes * 60);
        service.RefreshTokenLifetime.Should().Be(TimeSpan.FromDays(refreshTokenDays));
        token.ValidTo.Should().Be(Now.UtcDateTime.AddMinutes(accessTokenMinutes));
    }

    [Theory]
    [InlineData("Jwt:AccessTokenMinutes", "fifteen")]
    [InlineData("Jwt:AccessTokenMinutes", "1.5")]
    [InlineData("Jwt:AccessTokenMinutes", "2147483648")] // int.MaxValue + 1
    [InlineData("Jwt:RefreshTokenDays", "-2147483649")] // int.MinValue - 1
    public void AddJwtOptions_NonIntegerOrOverflowingLifetime_FailsToBindWithTheSettingName(string key, string value)
    {
        // Arrange
        var settings = ValidSettings();
        settings[key] = value;
        using var provider = BuildProvider(settings);

        // Act
        var act = () => provider.GetRequiredService<IOptions<JwtOptions>>().Value;

        // Assert: the binder's message names the setting; it never contains the signing key
        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{key}*")
            .Which.ToString().Should().NotContain(Key32Bytes);
    }

    [Fact]
    public void AddJwtOptions_MalformedSigningKey_FailureNeverContainsTheValue()
    {
        // Arrange: a distinctive non-secret value that is not valid Base64
        const string malformed = "malformed-key-value-7Qx!";
        var settings = ValidSettings();
        settings["Jwt:SigningKey"] = malformed;
        using var provider = BuildProvider(settings);

        // Act
        var act = () => provider.GetRequiredService<IOptions<JwtOptions>>().Value;

        // Assert: neither the message nor the full exception text (stack, inner exceptions)
        act.Should().Throw<OptionsValidationException>()
            .Which.ToString().Should().NotContain(malformed);
    }

    [Fact]
    public void AddJwtOptions_SeveralInvalidValues_ReportsEveryFailureAtOnce()
    {
        // Arrange: an empty Jwt section with out-of-range lifetimes
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Jwt:AccessTokenMinutes"] = "0",
            ["Jwt:RefreshTokenDays"] = "0"
        });

        // Act
        var act = () => provider.GetRequiredService<IOptions<JwtOptions>>().Value;

        // Assert: missing key, issuer, audience and both lifetimes (Base64 and length
        // rules do not apply to a missing key)
        act.Should().Throw<OptionsValidationException>().Which.Failures.Should().HaveCount(5);
    }

    [Fact]
    public void StartupValidator_InvalidJwtSection_ThrowsBeforeAnyServiceReadsTheOptions()
    {
        // Arrange: the host runs IStartupValidator when it starts. It is registered only
        // because AddJwtOptions calls ValidateOnStart.
        var settings = ValidSettings();
        settings["Jwt:SigningKey"] = Key31Bytes;
        using var provider = BuildProvider(settings);
        var validator = provider.GetRequiredService<IStartupValidator>();

        // Act
        var act = validator.Validate;

        // Assert
        act.Should().Throw<OptionsValidationException>()
            .WithMessage("*Jwt:SigningKey must decode to at least 32 bytes*");
    }

    [Fact]
    public void StartupValidator_ValidJwtSection_DoesNotThrow()
    {
        // Arrange
        using var provider = BuildProvider(ValidSettings());
        var validator = provider.GetRequiredService<IStartupValidator>();

        // Act
        var act = validator.Validate;

        // Assert
        act.Should().NotThrow();
    }

    // ---- Helpers (called explicitly in each Arrange section) ----

    private static Dictionary<string, string?> ValidSettings() => new()
    {
        ["Jwt:Issuer"] = "test-issuer",
        ["Jwt:Audience"] = "test-audience",
        ["Jwt:SigningKey"] = Key32Bytes,
        ["Jwt:AccessTokenMinutes"] = "20",
        ["Jwt:RefreshTokenDays"] = "14"
    };

    private static ServiceProvider BuildProvider(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddJwtOptions(configuration);
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);
        services.AddSingleton(clock);
        services.AddSingleton<TokenService>();
        return services.BuildServiceProvider();
    }

    private static string KeyOfLength(int bytes) =>
        Convert.ToBase64String(Enumerable.Range(0, bytes).Select(i => (byte)i).ToArray());
}
