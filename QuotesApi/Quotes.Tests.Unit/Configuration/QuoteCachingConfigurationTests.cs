using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuotesApi.Caching;
using QuotesApi.Extensions;
using Xunit;

namespace Quotes.Tests.Unit.Configuration;

// Day 21: the settings behind the quote list cache. Nothing here opens a Redis connection:
// RedisCache connects lazily, and these tests only look at registrations and options.
public sealed class QuoteCachingConfigurationTests
{
    // A made-up secret that must never appear in an error message.
    private const string FakePassword = "not-a-real-password-123";

    [Theory]
    [InlineData("00:00:10", "00:01:00", 20, true)]
    [InlineData("00:00:10", "00:00:10", 1, true)]            // L2 lifetime equal to L1: allowed
    [InlineData("00:00:00", "00:01:00", 20, false)]          // L1 must be above zero
    [InlineData("00:01:00", "00:00:10", 20, false)]          // L2 must not expire before L1
    [InlineData("00:00:10", "00:01:00", 0, false)]           // at least one page
    [InlineData("00:00:10", "00:01:00", 1001, false)]        // above the cap: unbounded keys
    public void IsValid_Settings_ReturnsExpectedResult(string local, string total, int maxPage, bool expected)
    {
        var options = new QuoteCacheOptions
        {
            LocalExpiration = TimeSpan.Parse(local),
            Expiration = TimeSpan.Parse(total),
            MaxCachedPage = maxPage,
        };

        options.IsValid().Should().Be(expected);
    }

    [Theory]
    [InlineData("00:00:00.250", true)]
    [InlineData("00:00:05", true)]      // the upper limit
    [InlineData("00:00:00", false)]     // zero would time every invalidation out at once
    [InlineData("00:00:05.001", false)] // a longer wait defeats the point of bounding it
    public void IsValid_InvalidationTimeout_ReturnsExpectedResult(string timeout, bool expected)
    {
        var options = new QuoteCacheOptions { InvalidationTimeout = TimeSpan.Parse(timeout, System.Globalization.CultureInfo.InvariantCulture) };

        options.IsValid().Should().Be(expected);
    }

    [Fact]
    public void AddQuoteCaching_NoRedisSetting_RegistersNoDistributedCache()
    {
        var services = new ServiceCollection().AddLogging();

        services.AddQuoteCaching(Config());

        services.Should().NotContain(d => d.ServiceType == typeof(IDistributedCache));
    }

    [Fact]
    public void AddQuoteCaching_RedisSettingPresent_RegistersRedisAsDistributedCache()
    {
        var services = new ServiceCollection().AddLogging();

        services.AddQuoteCaching(Config(("Redis:ConnectionString", $"127.0.0.1:6379,password={FakePassword}")));

        services.Should().Contain(d => d.ServiceType == typeof(IDistributedCache));
        using var provider = services.BuildServiceProvider();
        var redis = provider.GetRequiredService<IOptions<RedisCacheOptions>>().Value;
        redis.ConfigurationOptions!.AbortOnConnectFail.Should().BeFalse("Redis being down at startup must not stop the API");
    }

    [Fact]
    public void AddQuoteCaching_RedisStringWithoutTimeouts_AppliesTheBoundedDefaults()
    {
        var redis = RedisOptionsFor($"127.0.0.1:6379,password={FakePassword}");

        redis.ConnectTimeout.Should().Be(500);
        redis.SyncTimeout.Should().Be(500);
        redis.AsyncTimeout.Should().Be(500);
    }

    [Fact]
    public void AddQuoteCaching_RedisStringWithTimeouts_KeepsTheExplicitValues()
    {
        var redis = RedisOptionsFor("127.0.0.1:6379,connectTimeout=1500,syncTimeout=2500,asyncTimeout=3500");

        redis.ConnectTimeout.Should().Be(1500);
        redis.SyncTimeout.Should().Be(2500);
        redis.AsyncTimeout.Should().Be(3500);
    }

    [Fact]
    public void AddQuoteCaching_RedisStringSettingOneTimeout_DefaultsOnlyTheOthers()
    {
        var redis = RedisOptionsFor("127.0.0.1:6379,SyncTimeout=2000");

        redis.ConnectTimeout.Should().Be(500);
        redis.SyncTimeout.Should().Be(2000, "option names are case-insensitive and an explicit value always wins");
        redis.AsyncTimeout.Should().Be(500);
    }

    [Fact]
    public void AddQuoteCaching_RedisStringExplicitlySettingTheLibraryDefault_IsNotOverwritten()
    {
        // 5000 ms is also StackExchange.Redis's own default; an explicit choice of it must still win.
        var redis = RedisOptionsFor("127.0.0.1:6379,connectTimeout=5000,syncTimeout=5000,asyncTimeout=5000");

        redis.ConnectTimeout.Should().Be(5000);
        redis.SyncTimeout.Should().Be(5000);
        redis.AsyncTimeout.Should().Be(5000);
    }

    [Fact]
    public void AddQuoteCaching_InvalidRedisConnectionString_FailsWithoutEchoingTheSecret()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddQuoteCaching(Config(("Redis:ConnectionString", $"127.0.0.1:6379,notAnOption=1,password={FakePassword}")));
        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IOptions<RedisCacheOptions>>().Value;

        act.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain("Redis:ConnectionString").And.NotContain(FakePassword);
    }

    [Fact]
    public void AddQuoteCaching_InvalidCachingSettings_FailValidation()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddQuoteCaching(Config(("Caching:LocalExpiration", "00:05:00"), ("Caching:Expiration", "00:01:00")));
        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IOptions<QuoteCacheOptions>>().Value;

        act.Should().Throw<OptionsValidationException>().WithMessage("*Caching is invalid*");
    }

    [Fact]
    public void AddQuoteCaching_RegistersOneEpochPerApplicationLifetime()
    {
        // One service provider = one application lifetime; a second provider stands for a restart or another instance.
        QuoteCacheEpoch Epoch(out QuoteCacheEpoch again)
        {
            var services = new ServiceCollection().AddLogging();
            services.AddQuoteCaching(Config());
            var provider = services.BuildServiceProvider();
            again = provider.GetRequiredService<QuoteCacheEpoch>();
            return provider.GetRequiredService<QuoteCacheEpoch>();
        }

        var first = Epoch(out var firstAgain);
        var second = Epoch(out _);

        first.Should().BeSameAs(firstAgain, "the epoch must not change during one lifetime");
        first.Value.Should().NotBe(second.Value, "every lifetime has its own namespace");
    }

    [Fact]
    public void AddQuoteCaching_NoSettings_UsesTheDocumentedDefaults()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddQuoteCaching(Config());
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<QuoteCacheOptions>>().Value;

        options.LocalExpiration.Should().Be(TimeSpan.FromSeconds(10));
        options.Expiration.Should().Be(TimeSpan.FromSeconds(60));
        options.MaxCachedPage.Should().Be(20);
        options.InvalidationTimeout.Should().Be(TimeSpan.FromMilliseconds(250));
    }

    private static StackExchange.Redis.ConfigurationOptions RedisOptionsFor(string connectionString)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddQuoteCaching(Config(("Redis:ConnectionString", connectionString)));
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<RedisCacheOptions>>().Value.ConfigurationOptions!;
    }

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();
}
