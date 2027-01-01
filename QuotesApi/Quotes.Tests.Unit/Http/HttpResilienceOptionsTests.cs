using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using QuotesApi.Extensions;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.Http;

// Settings for the resilience pipeline: required defaults, configuration and environment
// variable binding, startup validation, and the mapping to IHttpClientFactory's lifetime.
public sealed class HttpResilienceOptionsTests
{
    [Fact]
    public void Defaults_MatchTheAssessmentRequirements()
    {
        var o = new HttpResilienceOptions();

        o.BulkheadPermitLimit.Should().Be(10);
        o.BulkheadQueueLimit.Should().Be(0);
        o.MaxRetryAttempts.Should().Be(3);
        o.UseJitter.Should().BeTrue();
        o.InitialRetryDelay.Should().Be(TimeSpan.FromMilliseconds(500));
        o.BreakerFailureRatio.Should().Be(0.5);
        o.BreakerSamplingDuration.Should().Be(TimeSpan.FromSeconds(30));
        o.TotalTimeout.Should().Be(TimeSpan.FromSeconds(10));
        o.AttemptTimeout.Should().Be(TimeSpan.FromSeconds(3));
        new HttpResilienceOptionsValidator().Validate(null, o).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Bind_AppsettingsStyleValues_OverrideTheDefaults()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["HttpResilience:MaxRetryAttempts"] = "5",
            ["HttpResilience:BulkheadPermitLimit"] = "25",
            ["HttpResilience:BulkheadQueueLimit"] = "3",
            ["HttpResilience:InitialRetryDelay"] = "00:00:01.250",
            ["HttpResilience:BreakerFailureRatio"] = "0.8",
            ["HttpResilience:TotalTimeout"] = "00:00:20",
            ["HttpResilience:HandlerLifetime"] = "00:05:00",
        }).Build();

        var o = Resolve(config);

        o.MaxRetryAttempts.Should().Be(5);
        o.BulkheadPermitLimit.Should().Be(25);
        o.BulkheadQueueLimit.Should().Be(3);
        o.InitialRetryDelay.Should().Be(TimeSpan.FromMilliseconds(1250));
        o.BreakerFailureRatio.Should().Be(0.8);
        o.TotalTimeout.Should().Be(TimeSpan.FromSeconds(20));
        o.HandlerLifetime.Should().Be(TimeSpan.FromMinutes(5));
        o.AttemptTimeout.Should().Be(TimeSpan.FromSeconds(3), "unset values keep their default");
    }

    [Fact]
    public void Bind_EnvironmentVariables_OverrideTheDefaults()
    {
        // The real environment-variable provider, with a private prefix so no other test sees
        // the variable. "__" is the section separator, as for HttpResilience__MaxRetryAttempts.
        const string prefix = "QUOTES_UNIT_TEST_";
        var variables = new Dictionary<string, string>
        {
            [prefix + "HttpResilience__MaxRetryAttempts"] = "2",
            [prefix + "HttpResilience__AttemptTimeout"] = "00:00:07",
            [prefix + "HttpResilience__TotalTimeout"] = "00:00:30",
        };
        try
        {
            foreach (var (name, value) in variables) Environment.SetEnvironmentVariable(name, value);
            var config = new ConfigurationBuilder().AddEnvironmentVariables(prefix).Build();

            var o = Resolve(config);

            o.MaxRetryAttempts.Should().Be(2);
            o.AttemptTimeout.Should().Be(TimeSpan.FromSeconds(7));
            o.TotalTimeout.Should().Be(TimeSpan.FromSeconds(30));
        }
        finally
        {
            foreach (var name in variables.Keys) Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Theory]
    [InlineData(nameof(HttpResilienceOptions.MaxRetryAttempts), "-1", "MaxRetryAttempts")]
    [InlineData(nameof(HttpResilienceOptions.MaxRetryAttempts), "0", "MaxRetryAttempts")]
    [InlineData(nameof(HttpResilienceOptions.MaxRetryAttempts), "11", "MaxRetryAttempts")]
    [InlineData(nameof(HttpResilienceOptions.BulkheadPermitLimit), "0", "BulkheadPermitLimit")]
    [InlineData(nameof(HttpResilienceOptions.BulkheadPermitLimit), "-1", "BulkheadPermitLimit")]
    [InlineData(nameof(HttpResilienceOptions.BulkheadQueueLimit), "-1", "BulkheadQueueLimit")]
    [InlineData(nameof(HttpResilienceOptions.InitialRetryDelay), "-00:00:01", "InitialRetryDelay")]
    [InlineData(nameof(HttpResilienceOptions.InitialRetryDelay), "00:00:00", "InitialRetryDelay")]
    [InlineData(nameof(HttpResilienceOptions.MaxRetryDelay), "00:00:00.100", "MaxRetryDelay")] // below the 500 ms initial delay
    [InlineData(nameof(HttpResilienceOptions.MaxRetryAfter), "-00:00:01", "MaxRetryAfter")]
    [InlineData(nameof(HttpResilienceOptions.BreakerFailureRatio), "0", "BreakerFailureRatio")]
    [InlineData(nameof(HttpResilienceOptions.BreakerFailureRatio), "-0.1", "BreakerFailureRatio")]
    [InlineData(nameof(HttpResilienceOptions.BreakerFailureRatio), "1.5", "BreakerFailureRatio")]
    [InlineData(nameof(HttpResilienceOptions.BreakerFailureRatio), "NaN", "BreakerFailureRatio")]
    [InlineData(nameof(HttpResilienceOptions.BreakerSamplingDuration), "00:00:00.100", "BreakerSamplingDuration")]
    [InlineData(nameof(HttpResilienceOptions.BreakerSamplingDuration), "-00:00:30", "BreakerSamplingDuration")]
    [InlineData(nameof(HttpResilienceOptions.BreakerBreakDuration), "-00:00:15", "BreakerBreakDuration")]
    [InlineData(nameof(HttpResilienceOptions.BreakerMinimumThroughput), "1", "BreakerMinimumThroughput")]
    [InlineData(nameof(HttpResilienceOptions.AttemptTimeout), "00:00:00", "AttemptTimeout")]
    [InlineData(nameof(HttpResilienceOptions.AttemptTimeout), "-00:00:03", "AttemptTimeout")]
    [InlineData(nameof(HttpResilienceOptions.TotalTimeout), "-00:00:10", "TotalTimeout")]
    [InlineData(nameof(HttpResilienceOptions.TotalTimeout), "00:00:03", "must be shorter than TotalTimeout")] // equals the attempt timeout
    [InlineData(nameof(HttpResilienceOptions.TotalTimeout), "00:00:02", "must be shorter than TotalTimeout")] // shorter than the attempt timeout
    [InlineData(nameof(HttpResilienceOptions.HandlerLifetime), "00:00:00", "HandlerLifetime")]
    [InlineData(nameof(HttpResilienceOptions.HandlerLifetime), "-00:01:00", "HandlerLifetime")]
    public void Validate_InvalidValue_IsRejectedWithTheSettingName(string property, string value, string expectedText)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"HttpResilience:{property}"] = value
        }).Build();
        using var provider = BuildProvider(config);

        var act = () => provider.GetRequiredService<IOptions<HttpResilienceOptions>>().Value;

        act.Should().Throw<OptionsValidationException>().Which.Message.Should().Contain(expectedText);
    }

    [Fact]
    public void HandlerLifetime_FromConfiguration_IsWhatIHttpClientFactoryUses()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["HttpResilience:HandlerLifetime"] = "00:07:00"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuotesHttpResilience(config);
        services.AddHttpClient("configured").AddQuotesResilience();
        services.AddHttpClient("not-resilient");
        using var provider = services.BuildServiceProvider();

        var factoryOptions = provider.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>();

        factoryOptions.Get("configured").HandlerLifetime.Should().Be(TimeSpan.FromMinutes(7));
        factoryOptions.Get("not-resilient").HandlerLifetime.Should().Be(TimeSpan.FromMinutes(2), "other clients keep the factory default");
    }

    private static HttpResilienceOptions Resolve(IConfiguration config)
    {
        using var provider = BuildProvider(config);
        return provider.GetRequiredService<IOptions<HttpResilienceOptions>>().Value;
    }

    private static ServiceProvider BuildProvider(IConfiguration config)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddQuotesHttpResilience(config);
        services.AddHttpClient("c").AddQuotesResilience(); // registers the validator, as the app does
        return services.BuildServiceProvider();
    }
}
