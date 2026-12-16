using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuotesApi.Extensions;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Integration.Resilience;

// The settings as the RUNNING application sees them: appsettings.json defaults, overrides
// through configuration, and a refusal to start on an invalid value.
public sealed class ResilienceHostConfigurationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RunningApp_WithoutOverrides_UsesTheRequiredDefaultsFromAppsettings()
    {
        await using var factory = new QuotesApiFactory();
        using var client = factory.CreateClient(); // starts the host

        var o = factory.Services.GetRequiredService<IOptions<HttpResilienceOptions>>().Value;

        Assert.Equal(3, o.MaxRetryAttempts);
        Assert.True(o.UseJitter);
        Assert.Equal(TimeSpan.FromMilliseconds(500), o.InitialRetryDelay);
        Assert.Equal(0.5, o.BreakerFailureRatio);
        Assert.Equal(TimeSpan.FromSeconds(30), o.BreakerSamplingDuration);
        Assert.Equal(TimeSpan.FromSeconds(10), o.TotalTimeout);
        Assert.Equal(TimeSpan.FromSeconds(3), o.AttemptTimeout);
        Assert.Equal(10, o.BreakerMinimumThroughput);
        Assert.Equal(TimeSpan.FromSeconds(15), o.BreakerBreakDuration);
        Assert.Equal(TimeSpan.FromSeconds(5), o.MaxRetryDelay);
        Assert.Equal(TimeSpan.FromMinutes(2), o.HandlerLifetime);
    }

    [Fact]
    public async Task RunningApp_ConfigurationOverride_ReachesTheEntraClientFactoryLifetime()
    {
        await using var factory = new QuotesApiFactory
        {
            SettingOverrides = new Dictionary<string, string?> { ["HttpResilience:HandlerLifetime"] = "00:09:00" }
        };
        using var client = factory.CreateClient();

        var lifetime = factory.Services
            .GetRequiredService<IOptionsMonitor<Microsoft.Extensions.Http.HttpClientFactoryOptions>>()
            .Get(EntraMetadataHttpClient.Name).HandlerLifetime;

        Assert.Equal(TimeSpan.FromMinutes(9), lifetime);
    }

    [Theory]
    [InlineData("HttpResilience:BreakerFailureRatio", "1.5", "BreakerFailureRatio")]
    [InlineData("HttpResilience:TotalTimeout", "-00:00:10", "TotalTimeout")]
    [InlineData("HttpResilience:AttemptTimeout", "00:00:20", "AttemptTimeout must be shorter than TotalTimeout")]
    [InlineData("HttpResilience:MaxRetryAttempts", "0", "MaxRetryAttempts")]
    public async Task Startup_InvalidResilienceSetting_StopsTheApplicationBeforeItServesTraffic(
        string key, string value, string expectedMessage)
    {
        await using var factory = new QuotesApiFactory
        {
            SettingOverrides = new Dictionary<string, string?> { [key] = value }
        };

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(expectedMessage, AuthApiTests.AllMessages(exception));
    }
}
