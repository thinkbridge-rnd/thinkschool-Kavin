using Microsoft.Extensions.DependencyInjection.Extensions;
using QuotesApi.Caching;
using QuotesApi.Repositories;
using StackExchange.Redis;

namespace QuotesApi.Extensions;

public static class CachingExtensions
{
    public const string RedisConnectionStringSetting = "Redis:ConnectionString";

    // Applied when the connection string does not set connectTimeout, syncTimeout or asyncTimeout.
    internal const int DefaultRedisTimeoutMilliseconds = 500;

    // HybridCache is always on: L1 (memory) works in every environment. L2 (Redis) is added
    // only when Redis:ConnectionString is set, so local runs and CI need no Redis. The
    // connection string holds the password, so it comes from User Secrets or the environment
    // (Redis__ConnectionString), never from a committed file, and is never logged.
    public static IServiceCollection AddQuoteCaching(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<QuoteCacheOptions>()
            .Bind(configuration.GetSection(QuoteCacheOptions.SectionName))
            .Validate(o => o.IsValid(),
                "Caching is invalid: LocalExpiration above zero, Expiration at least LocalExpiration, " +
                $"MaxCachedPage 1-{QuoteCacheOptions.MaxAllowedCachedPage}, " +
                "InvalidationTimeout above zero and at most 5 seconds.")
            .ValidateOnStart();

        var redis = configuration[RedisConnectionStringSetting];
        if (!string.IsNullOrWhiteSpace(redis))
        {
            services.AddStackExchangeRedisCache(options =>
            {
                options.InstanceName = "quotes-api:";
                options.ConfigurationOptions = ParseRedis(redis);
            });
        }

        services.AddHybridCache();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<QuoteCacheMetrics>();
        services.AddHostedService(provider => provider.GetRequiredService<QuoteCacheMetrics>());
        services.AddSingleton(_ => QuoteCacheEpoch.Create());
        services.AddSingleton<QuoteListCache>();

        // Decorates the repository registered by AddInfrastructure (call this after it).
        services.AddScoped<QuoteRepository>();
        services.AddScoped<IQuoteRepository>(provider => new InvalidatingQuoteRepository(
            provider.GetRequiredService<QuoteRepository>(),
            provider.GetRequiredService<QuoteListCache>(),
            provider.GetRequiredService<ILogger<InvalidatingQuoteRepository>>()));
        return services;
    }

    private static ConfigurationOptions ParseRedis(string connectionString)
    {
        ConfigurationOptions parsed;
        try
        {
            parsed = ConfigurationOptions.Parse(connectionString);
        }
        catch (ArgumentException)
        {
            // The parser's message can quote part of the string (the password), so it is not passed on.
            throw new InvalidOperationException($"{RedisConnectionStringSetting} is not a valid Redis connection string.");
        }

        // Redis down at startup must not stop the API: keep retrying in the background, and the
        // request path falls back to the database (HybridCache tolerates a failing L2).
        parsed.AbortOnConnectFail = false;

        // The library waits 5 s for each connect, read and write, and HybridCache pays that on a
        // cache miss while Redis is down (a read, then a write). Bound it, unless the string chose.
        if (!SetsOption(connectionString, "connectTimeout"))
            parsed.ConnectTimeout = DefaultRedisTimeoutMilliseconds;
        if (!SetsOption(connectionString, "syncTimeout"))
            parsed.SyncTimeout = DefaultRedisTimeoutMilliseconds;
        if (!SetsOption(connectionString, "asyncTimeout"))
            parsed.AsyncTimeout = DefaultRedisTimeoutMilliseconds;
        return parsed;
    }

    // ConfigurationOptions cannot tell "left at the default" from "set to the default value", so
    // the check is made on the string itself: an explicit setting, even 5000, is never replaced.
    private static bool SetsOption(string connectionString, string name) =>
        System.Text.RegularExpressions.Regex.IsMatch(
            connectionString, $@"(^|,)\s*{name}\s*=", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}
