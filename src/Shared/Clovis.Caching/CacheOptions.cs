namespace Clovis.Caching;

/// <summary>
/// Configuration options for two-tier near-cache.
/// </summary>
public sealed class TwoTierCacheOptions
{
    public const string SectionName = "Clovis:Caching:TwoTier";

    /// <summary>
    /// L1 MemoryCache options.
    /// </summary>
    public MemoryCacheOptions L1 { get; init; } = new();

    /// <summary>
    /// L2 Redis options.
    /// </summary>
    public RedisCacheOptions L2 { get; init; } = new();

    /// <summary>
    /// Invalidation channel name.
    /// </summary>
    public string InvalidationChannel { get; init; } = "clovis:cache:invalidation";

    /// <summary>
    /// Default TTL for L1 entries.
    /// </summary>
    public TimeSpan L1DefaultTtl { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Default TTL for L2 entries.
    /// </summary>
    public TimeSpan L2DefaultTtl { get; init; } = TimeSpan.FromHours(1);
}

/// <summary>
/// L1 MemoryCache options.
/// </summary>
public sealed class MemoryCacheOptions
{
    public int SizeLimit { get; init; } = 10000;
    public TimeSpan ExpirationScanFrequency { get; init; } = TimeSpan.FromMinutes(1);
    public double CompactionPercentage { get; init; } = 0.2;
}

/// <summary>
/// L2 Redis cache options.
/// </summary>
public sealed class RedisCacheOptions
{
    public string ConnectionString { get; init; } = "localhost:6379";
    public int Database { get; init; } = 0;
    public string KeyPrefix { get; init; } = "clovis:cache:";
    public int ConnectTimeout { get; init; } = 5000;
    public int SyncTimeout { get; init; } = 5000;
}

/// <summary>
/// Idempotency service options.
/// </summary>
public sealed class IdempotencyOptions
{
    public const string SectionName = "Clovis:Caching:Idempotency";

    public string RedisConnectionString { get; init; } = "localhost:6379";
    public int Database { get; init; } = 1;
    public string KeyPrefix { get; init; } = "clovis:idemp:";
    public TimeSpan InProgressTtl { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan CompletedTtl { get; init; } = TimeSpan.FromHours(24);
}