using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.UserSecrets;
using QuotesApi.Services;
using Xunit;

// A User Secrets ID for this test assembly only, so the host loads User Secrets for it.
// Its secrets.json is written only inside a UserSecretsSandbox (a temporary folder), never
// in the developer's real store; the API's own User Secrets (another ID) are never read.
[assembly: UserSecretsId(Quotes.Tests.Integration.ConfigurationPrecedenceTests.TestUserSecretsId)]

namespace Quotes.Tests.Integration;

// The configuration sources and order that WebApplication.CreateBuilder sets up for the
// API, checked with the real builder: each later source overrides the earlier ones, key
// by key. Changes process environment variables, so the collection never runs in parallel.
[Collection(nameof(ProcessEnvironmentCollection))]
public sealed class ConfigurationPrecedenceTests : IDisposable
{
    public const string TestUserSecretsId = "quotes-tests-integration-configuration-precedence";

    // Cleaned up by Dispose even if a test fails: environment variables, the sandbox, the
    // content root.
    private readonly EnvironmentVariableScope _environment = new();
    private readonly string _contentRoot;
    private readonly UserSecretsSandbox _userSecrets;

    public ConfigurationPrecedenceTests() : this(() => new UserSecretsSandbox(TestUserSecretsId))
    {
    }

    // The sandbox factory lets TestIsolationTests make sandbox creation fail.
    internal ConfigurationPrecedenceTests(Func<UserSecretsSandbox> createUserSecrets)
    {
        // Acquired inside the guard, so whatever was created before a failure is released:
        // xUnit does not call Dispose when the constructor throws.
        _contentRoot = Directory.CreateTempSubdirectory("Quotes.Tests.Integration-config-").FullName;
        try
        {
            _userSecrets = createUserSecrets(); // changes APPDATA, so acquired last
            WriteJson(Path.Combine(_contentRoot, "appsettings.json"),
                new { Jwt = new { Issuer = "from-appsettings", Audience = "from-appsettings" } });
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    [Theory]
    [InlineData(1, "from-appsettings")]
    [InlineData(2, "from-environment-file")]
    [InlineData(3, "from-user-secrets")]
    [InlineData(4, "from-environment-variable")]
    [InlineData(5, "from-command-line")]
    public void Development_EachLaterSourceOverridesTheEarlierOnes(int sources, string expectedIssuer)
    {
        // Arrange: sources 2..5 each set Jwt:Issuer only. Unset first, so a developer's
        // own Jwt__Issuer cannot change the result; it is restored afterwards.
        _environment.Set("Jwt__Issuer", null);
        if (sources >= 2)
            WriteJson(Path.Combine(_contentRoot, "appsettings.Development.json"),
                new { Jwt = new { Issuer = "from-environment-file" } });
        if (sources >= 3)
            _userSecrets.Write(new Dictionary<string, string> { ["Jwt:Issuer"] = "from-user-secrets" });
        if (sources >= 4)
            _environment.Set("Jwt__Issuer", "from-environment-variable");
        string[] args = sources >= 5 ? ["--Jwt:Issuer=from-command-line"] : [];

        // Act
        var options = BindJwtOptions("Development", args);

        // Assert: Audience is set only in appsettings.json, so it is still read from there
        options.Issuer.Should().Be(expectedIssuer);
        options.Audience.Should().Be("from-appsettings");
    }

    [Fact]
    public void Production_DoesNotLoadUserSecretsOrTheDevelopmentFile()
    {
        // Arrange
        _environment.Set("Jwt__Issuer", null);
        _environment.Set("Jwt__Audience", null);
        WriteJson(Path.Combine(_contentRoot, "appsettings.Development.json"),
            new { Jwt = new { Issuer = "from-development-file" } });
        WriteJson(Path.Combine(_contentRoot, "appsettings.Production.json"),
            new { Jwt = new { Audience = "from-production-file" } });
        _userSecrets.Write(new Dictionary<string, string> { ["Jwt:Issuer"] = "from-user-secrets" });

        // Act
        var options = BindJwtOptions("Production", []);

        // Assert
        options.Issuer.Should().Be("from-appsettings");
        options.Audience.Should().Be("from-production-file");
    }

    [Fact]
    public void Production_EnvironmentVariableSuppliesTheSigningKey()
    {
        // Arrange: how App Service passes a Key Vault reference (the Jwt__SigningKey app
        // setting) to the app once it has resolved the secret. Non-secret test value.
        const string testKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";
        _environment.Set("Jwt__SigningKey", testKey);

        // Act
        var options = BindJwtOptions("Production", []);

        // Assert
        options.SigningKey.Should().Be(testKey);
    }

    [Theory]
    [InlineData("appsettings.json")]
    [InlineData("appsettings.Development.json")]
    public void CommittedAppSettings_ContainNoSecretValues(string fileName)
    {
        // Arrange: the API's own files, copied to the test output by the project reference
        var path = Path.Combine(AppContext.BaseDirectory, fileName);
        var configuration = new ConfigurationBuilder().AddJsonFile(path, optional: false).Build();
        string[] secretNames = ["SigningKey", "Password", "ClientSecret", "ConnectionString", "InstrumentationKey"];

        // Act
        var secrets = configuration.AsEnumerable()
            .Where(pair => secretNames.Contains(pair.Key.Split(':')[^1], StringComparer.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(pair.Value))
            .Select(pair => pair.Key);

        // Assert: only setting names are reported, never values
        secrets.Should().BeEmpty();
    }

    [Fact]
    public void CommittedAppSettings_JwtSection_BindsTheNonSecretDefaults()
    {
        // Arrange
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false)
            .Build();

        // Act
        var options = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()!;

        // Assert
        options.Issuer.Should().Be("QuotesApi");
        options.Audience.Should().Be("QuotesApi.Clients");
        options.AccessTokenMinutes.Should().Be(15);
        options.RefreshTokenDays.Should().Be(7);
        options.SigningKey.Should().BeEmpty("the key comes from User Secrets or the environment");
    }

    public void Dispose()
    {
        try
        {
            _environment.Dispose();
            _userSecrets?.Dispose(); // null when its creation failed
        }
        finally
        {
            if (Directory.Exists(_contentRoot))
                Directory.Delete(_contentRoot, recursive: true); // created by this instance
        }
    }

    // ---- Helpers ----

    // The same builder Program uses, rooted at the temporary folder. ApplicationName
    // selects this assembly, so User Secrets come from TestUserSecretsId in the sandbox.
    private JwtOptions BindJwtOptions(string environment, string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            EnvironmentName = environment,
            ContentRootPath = _contentRoot,
            ApplicationName = typeof(ConfigurationPrecedenceTests).Assembly.GetName().Name
        });

        // Disposing the configuration stops its file watchers before the folders are deleted.
        using var configuration = builder.Configuration;
        return configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()!;
    }

    private static void WriteJson(string path, object content) =>
        File.WriteAllText(path, JsonSerializer.Serialize(content));
}
