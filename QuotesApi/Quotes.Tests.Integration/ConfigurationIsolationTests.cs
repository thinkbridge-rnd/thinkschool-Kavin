using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Quotes.Tests.Integration;

// The tests must give the same result on every machine. The developer's User Secrets
// (real Entra IDs, seed user) and environment variables must not reach the app under test.
public sealed class ConfigurationIsolationTests
{
    [Theory]
    [InlineData("Testing")]
    [InlineData("Development")] // the environment in which ASP.NET Core loads User Secrets
    public async Task TestHost_HasNoUserSecretsOrUnprefixedEnvironmentVariableSources(string environment)
    {
        await using var factory = new QuotesApiFactory();
        using var app = factory.WithWebHostBuilder(builder => builder.UseEnvironment(environment));

        var root = (IConfigurationRoot)app.Services.GetRequiredService<IConfiguration>();
        var sources = root.Providers.Select(provider => provider.ToString()).ToList();

        Assert.DoesNotContain(root.Providers, provider =>
            provider is JsonConfigurationProvider { Source.Path: "secrets.json" });
        Assert.DoesNotContain(root.Providers, provider =>
            provider is EnvironmentVariablesConfigurationProvider && provider.ToString() == "EnvironmentVariablesConfigurationProvider");
        // appsettings.json is still read, so production defaults stay under test.
        Assert.Contains(sources, source => source!.Contains("'appsettings.json'"));
    }

    [Theory]
    [InlineData("Testing")]
    [InlineData("Development")]
    public async Task EnvironmentVariables_DoNotReachTheApp(string environment)
    {
        // A key no other test uses, so setting it cannot affect tests running in parallel.
        const string variable = "QuotesApiIsolationProbe__Value";
        Environment.SetEnvironmentVariable(variable, "leaked-from-the-machine");
        try
        {
            await using var factory = new QuotesApiFactory();
            using var app = factory.WithWebHostBuilder(builder => builder.UseEnvironment(environment));
            var configuration = app.Services.GetRequiredService<IConfiguration>();

            Assert.Null(configuration["QuotesApiIsolationProbe:Value"]);
            // The test's own values are still applied.
            Assert.Equal(QuotesApiFactory.EntraTenantId, configuration["EntraId:TenantId"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }
}
