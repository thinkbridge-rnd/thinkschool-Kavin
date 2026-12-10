using System.Security.Claims;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NSubstitute;
using QuotesApi.Extensions;
using QuotesApi.Models;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.Configuration;

// How IOptions, IOptionsSnapshot and IOptionsMonitor see a configuration reload, using
// the real AddJwtOptions registration. Reload() on in-memory configuration raises the
// same change token a reloaded appsettings file or Key Vault provider would, but
// synchronously, so no file watcher or timing is involved.
public sealed class JwtOptionsLifetimeTests
{
    // Non-secret test keys: bytes 0..31 and bytes 32..63.
    private static readonly string KeyA = KeyFrom(0);
    private static readonly string KeyB = KeyFrom(32);

    // ---- IOptions<T>: singleton, computed once ----

    [Fact]
    public void IOptions_AfterReload_KeepsTheFirstValueForTheContainerLifetime()
    {
        // Arrange
        var configuration = BuildConfiguration();
        using var provider = BuildProvider(configuration);
        var options = provider.GetRequiredService<IOptions<JwtOptions>>();
        var first = options.Value;

        // Act
        Reload(configuration, "Jwt:Issuer", "issuer-v2");

        // Assert
        options.Value.Should().BeSameAs(first);
        options.Value.Issuer.Should().Be("issuer-v1");
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IOptions<JwtOptions>>().Value.Should().BeSameAs(first);
    }

    // ---- IOptionsSnapshot<T>: scoped, computed once per scope ----

    [Fact]
    public void IOptionsSnapshot_WithinOneScope_KeepsItsValueAfterReload()
    {
        // Arrange
        var configuration = BuildConfiguration();
        using var provider = BuildProvider(configuration);
        using var scope = provider.CreateScope();
        var snapshot = scope.ServiceProvider.GetRequiredService<IOptionsSnapshot<JwtOptions>>();
        var first = snapshot.Value;

        // Act
        Reload(configuration, "Jwt:Issuer", "issuer-v2");

        // Assert: one request sees one consistent set of values
        snapshot.Value.Should().BeSameAs(first);
        scope.ServiceProvider.GetRequiredService<IOptionsSnapshot<JwtOptions>>().Value
            .Issuer.Should().Be("issuer-v1");
    }

    [Fact]
    public void IOptionsSnapshot_NewScopeAfterReload_SeesTheNewValueWhileTheOldScopeDoesNot()
    {
        // Arrange
        var configuration = BuildConfiguration();
        using var provider = BuildProvider(configuration);
        using var oldScope = provider.CreateScope();
        var oldValue = oldScope.ServiceProvider.GetRequiredService<IOptionsSnapshot<JwtOptions>>().Value;

        // Act
        Reload(configuration, "Jwt:Issuer", "issuer-v2");
        using var newScope = provider.CreateScope();
        var newValue = newScope.ServiceProvider.GetRequiredService<IOptionsSnapshot<JwtOptions>>().Value;

        // Assert
        oldValue.Issuer.Should().Be("issuer-v1");
        newValue.Issuer.Should().Be("issuer-v2");
        newValue.Should().NotBeSameAs(oldValue);
    }

    [Fact]
    public void IOptionsSnapshot_ResolvedFromTheRootProvider_IsRejected()
    {
        // Arrange: scope validation, as the Development host enables it
        var configuration = BuildConfiguration();
        using var provider = BuildProvider(configuration, validateScopes: true);

        // Act
        var act = () => provider.GetRequiredService<IOptionsSnapshot<JwtOptions>>();

        // Assert: a scoped snapshot cannot be captured by a singleton such as TokenService
        act.Should().Throw<InvalidOperationException>().WithMessage("*scoped*");
    }

    // ---- IOptionsMonitor<T>: singleton, updated on every change ----

    [Fact]
    public void IOptionsMonitor_AfterReload_CurrentValueIsTheNewValue()
    {
        // Arrange
        var configuration = BuildConfiguration();
        using var provider = BuildProvider(configuration);
        var monitor = provider.GetRequiredService<IOptionsMonitor<JwtOptions>>();
        var before = monitor.CurrentValue;

        // Act
        Reload(configuration, "Jwt:Issuer", "issuer-v2");

        // Assert
        before.Issuer.Should().Be("issuer-v1");
        monitor.CurrentValue.Issuer.Should().Be("issuer-v2");
        monitor.Get(Options.DefaultName).Should().BeSameAs(monitor.CurrentValue);
    }

    [Fact]
    public void IOptionsMonitor_OnChange_NotifiesWithTheNewValidatedValueUntilDisposed()
    {
        // Arrange
        var configuration = BuildConfiguration();
        using var provider = BuildProvider(configuration);
        var monitor = provider.GetRequiredService<IOptionsMonitor<JwtOptions>>();
        var notifications = new List<(string Issuer, string? Name)>();
        var subscription = monitor.OnChange((options, name) => notifications.Add((options.Issuer, name)));

        // Act
        Reload(configuration, "Jwt:Issuer", "issuer-v2");
        subscription!.Dispose();
        Reload(configuration, "Jwt:Issuer", "issuer-v3");

        // Assert: one notification, for the default (unnamed) options instance
        notifications.Should().Equal(("issuer-v2", Options.DefaultName));
        monitor.CurrentValue.Issuer.Should().Be("issuer-v3");
    }

    [Fact]
    public void IOptionsMonitor_ReloadToAWeakKey_IsRejectedWhileIOptionsKeepsTheValidatedValue()
    {
        // Arrange
        var configuration = BuildConfiguration();
        using var provider = BuildProvider(configuration);
        var options = provider.GetRequiredService<IOptions<JwtOptions>>();
        var monitor = provider.GetRequiredService<IOptionsMonitor<JwtOptions>>();
        _ = options.Value;
        var notified = false;
        using var subscription = monitor.OnChange(_ => notified = true);

        // Act: the monitor recomputes during Reload, so validation fails right there
        var reload = () => Reload(configuration, "Jwt:SigningKey", Convert.ToBase64String(new byte[16]));

        // Assert: the weak key is never handed out, and listeners are not told about it
        reload.Should().Throw<Exception>()
            .Which.Should().Match<Exception>(e => ContainsValidationFailure(e, "at least 32 bytes"));
        var readMonitor = () => monitor.CurrentValue;
        readMonitor.Should().Throw<OptionsValidationException>();
        notified.Should().BeFalse();
        options.Value.SigningKey.Should().Be(KeyA);
    }

    // ---- Why TokenService uses IOptions: tokens and their validation must agree ----

    [Fact]
    public async Task TokenService_SigningKeyReloaded_KeepsSigningWithTheStartupKey()
    {
        // Arrange
        var configuration = BuildConfiguration();
        using var provider = BuildProvider(configuration);
        var service = provider.GetRequiredService<TokenService>();
        var user = new User("reload@example.test", "not-a-real-hash");
        var before = service.CreateAccessToken(user);

        // Act
        Reload(configuration, "Jwt:SigningKey", KeyB);
        var after = service.CreateAccessToken(user);

        // Assert: both tokens validate with the startup key that JwtBearer also uses
        // (it reads IOptions too), and neither with the reloaded key
        (await ValidateAsync(before, KeyA)).IsValid.Should().BeTrue();
        (await ValidateAsync(after, KeyA)).IsValid.Should().BeTrue();
        (await ValidateAsync(after, KeyB)).IsValid.Should().BeFalse();
        provider.GetRequiredService<IOptionsMonitor<JwtOptions>>().CurrentValue.SigningKey.Should().Be(KeyB,
            "the monitor does see the new key, which is why TokenService must not read it");
    }

    // ---- Helpers (called explicitly in each Arrange section) ----

    private static IConfigurationRoot BuildConfiguration() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "issuer-v1",
            ["Jwt:Audience"] = "test-audience",
            ["Jwt:SigningKey"] = KeyA
        }).Build();

    private static ServiceProvider BuildProvider(IConfiguration configuration, bool validateScopes = false)
    {
        var services = new ServiceCollection();
        services.AddJwtOptions(configuration);
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(new DateTimeOffset(2026, 4, 5, 6, 7, 8, TimeSpan.Zero));
        services.AddSingleton(clock);
        services.AddSingleton<TokenService>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = validateScopes });
    }

    // Sets the value in every provider, then raises the reload change token.
    private static void Reload(IConfigurationRoot configuration, string key, string value)
    {
        configuration[key] = value;
        configuration.Reload();
    }

    private static Task<TokenValidationResult> ValidateAsync(string token, string base64Key) =>
        new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = "issuer-v1",
            ValidAudience = "test-audience",
            IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(base64Key)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateLifetime = false // the fixed test clock is in the past
        });

    private static bool ContainsValidationFailure(Exception exception, string text) => exception switch
    {
        OptionsValidationException validation => validation.Message.Contains(text),
        AggregateException aggregate => aggregate.InnerExceptions.Any(inner => ContainsValidationFailure(inner, text)),
        _ => exception.InnerException is not null && ContainsValidationFailure(exception.InnerException, text)
    };

    private static string KeyFrom(int firstByte) =>
        Convert.ToBase64String(Enumerable.Range(firstByte, 32).Select(i => (byte)i).ToArray());
}
