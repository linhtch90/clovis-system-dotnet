namespace Clovis.Caching;

using Clovis.Observability;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

/// <summary>
/// Two-tier near-cache with L1 (MemoryCache) and L2 (Redis) with single-flight stampede protection.
/// </summary>
/// <typeparam name="TKey">Cache key type.</typeparam>
/// <typeparam name="TValue">Cache value type.</typeparam>
public sealed class TwoTierNearCache<TKey, TValue> : IDisposable where TKey : notnull
{
    private readonly IMemoryCache _l1Cache;
    private readonly IDatabase _l2Cache;
    private readonly ISubscriber _subscriber;
    private readonly TwoTierCacheOptions _options;
    private readonly Meter _meter;
    private readonly Counter<long> _l1Hits;
    private readonly Counter<long> _l1Misses;
    private readonly Counter<long> _l2Hits;
    private readonly Counter<long> _l2Misses;
    private readonly Counter<long> _invalidations;
    private readonly Counter<long> _stampedeCoalesced;
    private readonly ConcurrentDictionary<TKey, Lazy<Task<TValue?>>> _inFlight = new();
    private readonly CancellationTokenSource _cts = new();
    private bool _disposed;

    public TwoTierNearCache(
        IMemoryCache memoryCache,
        IConnectionMultiplexer redis,
        IOptions<TwoTierCacheOptions> options)
    {
        _l1Cache = memoryCache;
        _options = options.Value;

        var redisDb = redis.GetDatabase(_options.L2.Database);
        _l2Cache = redisDb;
        _subscriber = redis.GetSubscriber();

        _meter = new Meter("Clovis.Caching");
        _l1Hits = _meter.CreateCounter<long>("clovis.cache.l1.hits", description: "L1 cache hits");
        _l1Misses = _meter.CreateCounter<long>("clovis.cache.l1.misses", description: "L1 cache misses");
        _l2Hits = _meter.CreateCounter<long>("clovis.cache.l2.hits", description: "L2 cache hits");
        _l2Misses = _meter.CreateCounter<long>("clovis.cache.l2.misses", description: "L2 cache misses");
        _invalidations = _meter.CreateCounter<long>("clovis.cache.invalidations", description: "Cache invalidations received");
        _stampedeCoalesced = _meter.CreateCounter<long>("clovis.cache.stampede.coalesced", description: "Stampede requests coalesced");

        SubscribeToInvalidations();
    }

    /// <summary>
    /// Gets a value from cache, fetching from source if not present.
    /// </summary>
    public async Task<TValue?> GetOrAddAsync(
        TKey key,
        Func<CancellationToken, Task<TValue?>> factory,
        TimeSpan? l1Ttl = null,
        TimeSpan? l2Ttl = null,
        CancellationToken cancellationToken = default)
    {
        var l1Key = GetL1Key(key);
        var l2Key = GetL2Key(key);

        if (_l1Cache.TryGetValue(l1Key, out TValue? l1Value))
        {
            _l1Hits.Add(1);
            return l1Value;
        }

        _l1Misses.Add(1);

        var lazy = _inFlight.GetOrAdd(key, _ => new Lazy<Task<TValue?>>(
            async () =>
            {
                var l2Value = await GetFromL2Async(l2Key, cancellationToken);
                if (l2Value is not null)
                {
                    _l2Hits.Add(1);
                    SetL1(l1Key, l2Value, l1Ttl ?? _options.L1DefaultTtl);
                    return l2Value;
                }

                _l2Misses.Add(1);

                var freshValue = await factory(cancellationToken);
                if (freshValue is not null)
                {
                    await SetL2Async(l2Key, freshValue, l2Ttl ?? _options.L2DefaultTtl, cancellationToken);
                    SetL1(l1Key, freshValue, l1Ttl ?? _options.L1DefaultTtl);
                }

                return freshValue;
            }, LazyThreadSafetyMode.ExecutionAndPublication));

        try
        {
            var result = await lazy.Value;
            return result;
        }
        finally
        {
            _inFlight.TryRemove(key, out _);
        }
    }

    /// <summary>
    /// Invalidates a key in both L1 and L2, and publishes invalidation to other nodes.
    /// </summary>
    public async Task InvalidateAsync(TKey key, CancellationToken cancellationToken = default)
    {
        var l1Key = GetL1Key(key);
        var l2Key = GetL2Key(key);

        _l1Cache.Remove(l1Key);
        await _l2Cache.KeyDeleteAsync(l2Key);
        await PublishInvalidation(key, cancellationToken);
    }

    /// <summary>
    /// Sets a value directly in both caches.
    /// </summary>
    public async Task SetAsync(TKey key, TValue value, TimeSpan? l1Ttl = null, TimeSpan? l2Ttl = null, CancellationToken cancellationToken = default)
    {
        var l1Key = GetL1Key(key);
        var l2Key = GetL2Key(key);

        SetL1(l1Key, value, l1Ttl ?? _options.L1DefaultTtl);
        await SetL2Async(l2Key, value, l2Ttl ?? _options.L2DefaultTtl, cancellationToken);
    }

    private async Task<TValue?> GetFromL2Async(string l2Key, CancellationToken cancellationToken)
    {
        var json = await _l2Cache.StringGetAsync(l2Key);
        if (json.IsNullOrEmpty) return default;

        return System.Text.Json.JsonSerializer.Deserialize<TValue>((string)json!);
    }

    private async Task SetL2Async(string l2Key, TValue value, TimeSpan ttl, CancellationToken cancellationToken)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(value);
        await _l2Cache.StringSetAsync(l2Key, json, ttl);
    }

    private void SetL1(string l1Key, TValue value, TimeSpan ttl)
    {
        _l1Cache.Set(l1Key, value, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = ttl,
            Size = 1
        });
    }

    private string GetL1Key(TKey key) => $"L1:{key}";
    private string GetL2Key(TKey key) => $"{_options.L2.KeyPrefix}{key}";

    private void SubscribeToInvalidations()
    {
        _ = Task.Run(async () =>
        {
            await _subscriber.SubscribeAsync(RedisChannel.Literal(_options.InvalidationChannel), (channel, message) =>
            {
                var key = message.ToString();
                if (typeof(TKey) == typeof(string) && key is TKey typedKey)
                {
                    var l1Key = GetL1Key(typedKey);
                    _l1Cache.Remove(l1Key);
                    _invalidations.Add(1, new KeyValuePair<string, object?>("key_type", typeof(TKey).Name));
                }
            });
        }, _cts.Token);
    }

    private async Task PublishInvalidation(TKey key, CancellationToken cancellationToken)
    {
        var keyString = key.ToString();
        if (!string.IsNullOrEmpty(keyString))
        {
            await _subscriber.PublishAsync(RedisChannel.Literal(_options.InvalidationChannel), keyString);
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _cts.Cancel();
            _cts.Dispose();
            _meter.Dispose();
            _disposed = true;
        }
    }
}