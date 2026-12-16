namespace Clovis.Caching;

using Clovis.Common.Domain;
using Clovis.Observability;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using System.Diagnostics.Metrics;

/// <summary>
/// Atomic idempotency service using Redis Lua scripts.
/// Implements SET NX PX pattern with 24-hour receipt replay.
/// </summary>
public sealed class RedisIdempotencyService : IDisposable
{
    private readonly IDatabase _database;
    private readonly IdempotencyOptions _options;
    private readonly Meter _meter;
    private readonly Counter<long> _acquired;
    private readonly Counter<long> _replayed;
    private readonly Counter<long> _conflicts;
    private readonly Counter<long> _errors;
    private readonly LuaScript _acquireScript;
    private readonly LuaScript _completeScript;
    private readonly LuaScript _getReceiptScript;
    private bool _disposed;

    public RedisIdempotencyService(
        IConnectionMultiplexer redis,
        IOptions<IdempotencyOptions> options)
    {
        _options = options.Value;
        _database = redis.GetDatabase(_options.Database);

        _meter = new Meter("Clovis.Caching.Idempotency");
        _acquired = _meter.CreateCounter<long>("clovis.idempotency.acquired", description: "New idempotency keys acquired");
        _replayed = _meter.CreateCounter<long>("clovis.idempotency.replayed", description: "Idempotent replays served");
        _conflicts = _meter.CreateCounter<long>("clovis.idempotency.conflicts", description: "In-flight conflicts detected");
        _errors = _meter.CreateCounter<long>("clovis.idempotency.errors", description: "Idempotency errors");

        _acquireScript = LuaScript.Prepare(@"
            local key = KEYS[1]
            local inProgress = ARGV[1]
            local ttlMs = tonumber(ARGV[2])
            local result = redis.call('SET', key, inProgress, 'PX', ttlMs, 'NX')
            return result
        ");

        _completeScript = LuaScript.Prepare(@"
            local key = KEYS[1]
            local receipt = ARGV[1]
            local ttlMs = tonumber(ARGV[2])
            redis.call('SET', key, receipt, 'PX', ttlMs)
            return 1
        ");

        _getReceiptScript = LuaScript.Prepare(@"
            local key = KEYS[1]
            return redis.call('GET', key)
        ");
    }

    /// <summary>
    /// Attempts to acquire an idempotency lock.
    /// </summary>
    /// <returns>
    /// (Success, ReceiptJson). 
    /// Success=true, ReceiptJson=null: Acquired, caller should process and call CompleteAsync.
    /// Success=false, ReceiptJson!=null: Idempotent replay, return receipt.
    /// Success=false, ReceiptJson=null: In-flight conflict (409).
    /// </returns>
    public async Task<(bool Success, string? ReceiptJson)> TryAcquireAsync(
        IdempotencyKey key,
        TimeSpan? inProgressTtl = null,
        CancellationToken cancellationToken = default)
    {
        var redisKey = $"{_options.KeyPrefix}{key.Value}";
        var inProgressMarker = "__IN_PROGRESS__";
        var ttlMs = (long)(inProgressTtl ?? _options.InProgressTtl).TotalMilliseconds;

        try
        {
            var result = await _database.ScriptEvaluateAsync(
                _acquireScript,
                new { key = (RedisKey)redisKey, inProgress = inProgressMarker, ttlMs = ttlMs });

            if (result.IsNull) return (false, null);

            var acquired = (bool)result!;
            if (acquired)
            {
                _acquired.Add(1, new KeyValuePair<string, object?>("key", key.Value));
                return (true, null);
            }

            var existing = await _database.StringGetAsync(redisKey);
            if (existing.IsNullOrEmpty)
            {
                _errors.Add(1, new KeyValuePair<string, object?>("error", "empty_after_acquire"));
                return (false, null);
            }

            var value = existing.ToString();
            if (value == inProgressMarker)
            {
                _conflicts.Add(1, new KeyValuePair<string, object?>("key", key.Value));
                return (false, null);
            }

            _replayed.Add(1, new KeyValuePair<string, object?>("key", key.Value));
            return (false, value);
        }
        catch (Exception ex)
        {
            _errors.Add(1, new KeyValuePair<string, object?>("error", ex.GetType().Name));
            throw;
        }
    }

    /// <summary>
    /// Completes the idempotency key with the result receipt.
    /// </summary>
    public async Task CompleteAsync(
        IdempotencyKey key,
        string receiptJson,
        TimeSpan? completedTtl = null,
        CancellationToken cancellationToken = default)
    {
        var redisKey = $"{_options.KeyPrefix}{key.Value}";
        var ttlMs = (long)(completedTtl ?? _options.CompletedTtl).TotalMilliseconds;

        await _database.ScriptEvaluateAsync(
            _completeScript,
            new { key = (RedisKey)redisKey, receipt = receiptJson, ttlMs = ttlMs });
    }

    /// <summary>
    /// Gets the receipt for an idempotency key without acquiring.
    /// </summary>
    public async Task<string?> GetReceiptAsync(IdempotencyKey key, CancellationToken cancellationToken = default)
    {
        var redisKey = $"{_options.KeyPrefix}{key.Value}";

        var result = await _database.ScriptEvaluateAsync(
            _getReceiptScript,
            new { key = (RedisKey)redisKey });

        return result.IsNull ? null : result.ToString();
    }

    /// <summary>
    /// Releases an in-progress idempotency key (on processing failure).
    /// </summary>
    public async Task ReleaseAsync(IdempotencyKey key, CancellationToken cancellationToken = default)
    {
        var redisKey = $"{_options.KeyPrefix}{key.Value}";
        await _database.KeyDeleteAsync(redisKey);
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