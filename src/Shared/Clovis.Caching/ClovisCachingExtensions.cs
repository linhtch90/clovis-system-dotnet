namespace Clovis.Caching;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

/// <summary>
/// Extension methods for registering Clovis caching services.
/// </summary>
public static class ClovisCachingExtensions
{
    public static IServiceCollection AddClovisCaching(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<TwoTierCacheOptions>(configuration.GetSection(TwoTierCacheOptions.SectionName));
        services.Configure<IdempotencyOptions>(configuration.GetSection(IdempotencyOptions.SectionName));

        services.AddMemoryCache(options =>
        {
            var cacheOptions = configuration.GetSection(TwoTierCacheOptions.SectionName).Get<TwoTierCacheOptions>()!;
            options.SizeLimit = cacheOptions.L1.SizeLimit;
            options.ExpirationScanFrequency = cacheOptions.L1.ExpirationScanFrequency;
            options.CompactionPercentage = cacheOptions.L1.CompactionPercentage;
        });

        services.AddStackExchangeRedisCache(options =>
        {
            var cacheOptions = configuration.GetSection(TwoTierCacheOptions.SectionName).Get<TwoTierCacheOptions>()!;
            options.Configuration = cacheOptions.L2.ConnectionString;
            options.InstanceName = cacheOptions.L2.KeyPrefix;
        });

        services.AddSingleton<IConnectionMultiplexer>(sp =>
        {
            var cacheOptions = configuration.GetSection(TwoTierCacheOptions.SectionName).Get<TwoTierCacheOptions>()!;
            var config = ConfigurationOptions.Parse(cacheOptions.L2.ConnectionString);
            config.DefaultDatabase = cacheOptions.L2.Database;
            config.ConnectTimeout = cacheOptions.L2.ConnectTimeout;
            config.SyncTimeout = cacheOptions.L2.SyncTimeout;
            config.AbortOnConnectFail = false;
            return ConnectionMultiplexer.Connect(config);
        });

        services.AddSingleton(typeof(TwoTierNearCache<,>));
        services.AddSingleton<RedisIdempotencyService>();

        return services;
    }
}