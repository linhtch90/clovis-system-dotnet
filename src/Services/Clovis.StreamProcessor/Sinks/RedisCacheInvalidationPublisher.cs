namespace Clovis.StreamProcessor.Sinks;

using Clovis.StreamProcessor.Configuration;
using Clovis.Observability;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using System.Diagnostics.Metrics;

/// <summary>
/// Redis Pub/Sub publisher for cache invalidation.
/// Broadcasts invalidation messages to all service instances.
/// </summary>
public sealed class RedisCacheInvalidationPublisher : IAsyncDisposable
{
    private readonly ISubscriber _subscriber;
    private readonly RedisInvalidationOptions _options;
    private readonly Meter _meter;
    private readonly Counter<long> _invalidationsPublished;
    private bool _disposed;

    public RedisCacheInvalidationPublisher(
        IConnectionMultiplexer redis,
        IOptions<RedisInvalidationOptions> options)
    {
        _options = options.Value;
        _subscriber = redis.GetSubscriber();

        _meter = new Meter("Clovis.StreamProcessor.RedisInvalidation");
        _invalidationsPublished = _meter.CreateCounter<long>("clovis.cache.invalidations.published", description: "Cache invalidations published");
    }

    /// <summary>
    /// Publishes cache invalidation for a specific key.
    /// </summary>
    public async Task InvalidateAsync(string key, CancellationToken cancellationToken = default)
    {
        await _subscriber.PublishAsync(RedisChannel.Literal(_options.Channel), key);
        _invalidationsPublished.Add(1, new KeyValuePair<string, object?>("key_pattern", key));
    }

    /// <summary>
    /// Publishes cache invalidation for multiple keys.
    /// </summary>
    public async Task InvalidateAsync(IEnumerable<string> keys, CancellationToken cancellationToken = default)
    {
        foreach (var key in keys)
        {
            await InvalidateAsync(key, cancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _meter.Dispose();
    }
}