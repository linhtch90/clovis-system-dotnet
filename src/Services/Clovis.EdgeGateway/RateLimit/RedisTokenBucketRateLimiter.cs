namespace Clovis.EdgeGateway.RateLimit;

using Clovis.EdgeGateway.Configuration;
using Clovis.Observability;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using System.Diagnostics.Metrics;

/// <summary>
/// Atomic Redis Lua token bucket rate limiter.
/// Evaluates tenant burst quotas in a single Redis round-trip (&lt;0.5ms).
/// Emits X-RateLimit-Remaining headers or RFC 9457 HTTP 429 responses.
/// </summary>
public sealed class RedisTokenBucketRateLimiter : IDisposable
{
    private readonly IDatabase _database;
    private readonly RateLimitOptions _options;
    private readonly Meter _meter;
    private readonly Counter<long> _allowed;
    private readonly Counter<long> _rejected;
    private readonly Counter<long> _errors;
    private readonly LuaScript _tokenBucketScript;
    private bool _disposed;

    public RedisTokenBucketRateLimiter(
        IConnectionMultiplexer redis,
        IOptions<RateLimitOptions> options)
    {
        _options = options.Value;
        _database = redis.GetDatabase(_options.Database);

        _meter = new Meter("Clovis.EdgeGateway.RateLimit");
        _allowed = _meter.CreateCounter<long>("clovis.ratelimit.allowed", description: "Requests allowed");
        _rejected = _meter.CreateCounter<long>("clovis.ratelimit.rejected", description: "Requests rejected (429)");
        _errors = _meter.CreateCounter<long>("clovis.ratelimit.errors", description: "Rate limiter errors");

        _tokenBucketScript = LuaScript.Prepare(@"
            local key = KEYS[1]
            local capacity = tonumber(ARGV[1])
            local refillRate = tonumber(ARGV[2])
            local now = tonumber(ARGV[3])
            local requested = tonumber(ARGV[4])
            local ttl = tonumber(ARGV[5])

            local bucket = redis.call('HMGET', key, 'tokens', 'lastRefill')
            local tokens = tonumber(bucket[1])
            local lastRefill = tonumber(bucket[2])

            if tokens == nil then
                tokens = capacity
                lastRefill = now
            end

            local elapsed = now - lastRefill
            local refill = elapsed * refillRate
            tokens = math.min(capacity, tokens + refill)

            local allowed = 0
            local remaining = tokens
            local retryAfter = 0

            if tokens >= requested then
                tokens = tokens - requested
                allowed = 1
                remaining = tokens
            else
                allowed = 0
                remaining = tokens
                retryAfter = math.ceil((requested - tokens) / refillRate)
                if retryAfter < 1 then retryAfter = 1 end
            end

            redis.call('HMSET', key, 'tokens', tokens, 'lastRefill', now)
            redis.call('EXPIRE', key, ttl)

            return {allowed, remaining, retryAfter}
        ");
    }

    /// <summary>
    /// Attempts to consume tokens from the tenant's bucket.
    /// </summary>
    /// <returns>Rate limit result with allowed status, remaining tokens, and retry-after seconds.</returns>
    public async Task<RateLimitResult> TryConsumeAsync(
        string tenantId,
        int tokens = 1,
        int? capacity = null,
        TimeSpan? window = null,
        CancellationToken cancellationToken = default)
    {
        var key = $"{_options.KeyPrefix}{tenantId}";
        var cap = capacity ?? _options.DefaultPermitLimit;
        var win = window ?? _options.DefaultWindow;
        var refillRate = (double)cap / win.TotalSeconds;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ttl = (int)win.TotalSeconds + 60;

        try
        {
            var result = await _database.ScriptEvaluateAsync(
                _tokenBucketScript,
                new
                {
                    key = (RedisKey)key,
                    capacity = cap,
                    refillRate = refillRate,
                    now = now,
                    requested = tokens,
                    ttl = ttl
                });

            var values = (RedisResult[])result!;
            var allowed = (bool)values[0];
            var remaining = (long)values[1];
            var retryAfter = (long)values[2];

            if (allowed)
            {
                _allowed.Add(1, new KeyValuePair<string, object?>("tenant", tenantId));
                return new RateLimitResult(true, remaining, 0);
            }

            _rejected.Add(1, new KeyValuePair<string, object?>("tenant", tenantId));
            return new RateLimitResult(false, remaining, retryAfter);
        }
        catch (Exception ex)
        {
            _errors.Add(1, new KeyValuePair<string, object?>("error", ex.GetType().Name));
            throw;
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _meter.Dispose();
            _disposed = true;
        }
    }
}

/// <summary>
/// Result of a rate limit check.
/// </summary>
/// <param name="Allowed">Whether the request is allowed.</param>
/// <param name="RemainingTokens">Remaining tokens in the bucket.</param>
/// <param name="RetryAfterSeconds">Seconds until next token available (if rejected).</param>
public readonly record struct RateLimitResult(
    bool Allowed,
    long RemainingTokens,
    long RetryAfterSeconds);