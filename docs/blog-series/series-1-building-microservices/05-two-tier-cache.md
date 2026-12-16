---
title: "Part 5: Two-Tier Near-Cache — MemoryCache + Redis + Pub/Sub Invalidation"
series: "Series 1: Building .NET Microservices from Scratch"
tags: [.net10, caching, memorycache, redis, pubsub, near-cache, stampede]
date: 2026-02-12
---

## TL;DR

Build a high-performance two-tier near-cache (`TwoTierNearCache<T>`) with L1 `MemoryCache`, L2 Redis, single-flight stampede protection, and Redis Pub/Sub invalidation for cluster-wide coherence.

## Architecture

```
┌─────────────────────────────────────────────────────────────┐
│                    TwoTierNearCache<T>                       │
├─────────────────────────────────────────────────────────────┤
│  L1: MemoryCache (in-process)  ──▶ < 100µs                  │
│       Size: 10K entries, TTL: 5min                          │
├─────────────────────────────────────────────────────────────┤
│  L2: Redis (distributed)       ──▶ < 1ms                    │
│       TTL: 1hr, KeyPrefix: "clovis:cache:"                  │
├─────────────────────────────────────────────────────────────┤
│  Stampede Protection: ConcurrentDictionary<Key, Lazy<Task>> │
│  Invalidation: Redis Pub/Sub → L1 eviction                  │
└─────────────────────────────────────────────────────────────┘
```

## Core Implementation

```csharp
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

    public async Task<TValue?> GetOrAddAsync(
        TKey key,
        Func<CancellationToken, Task<TValue?>> factory,
        TimeSpan? l1Ttl = null,
        TimeSpan? l2Ttl = null,
        CancellationToken ct = default)
    {
        var l1Key = GetL1Key(key);
        var l2Key = GetL2Key(key);

        // L1 Hit
        if (_l1Cache.TryGetValue(l1Key, out TValue? l1Value))
        {
            _l1Hits.Add(1);
            return l1Value;
        }
        _l1Misses.Add(1);

        // Single-flight stampede protection
        var lazy = _inFlight.GetOrAdd(key, _ => new Lazy<Task<TValue?>>(
            async () =>
            {
                // L2 Check
                var l2Value = await GetFromL2Async(l2Key, ct);
                if (l2Value is not null)
                {
                    _l2Hits.Add(1);
                    SetL1(l1Key, l2Value, l1Ttl ?? _options.L1DefaultTtl);
                    return l2Value;
                }

                _l2Misses.Add(1);

                // Factory (DB/HTTP call)
                var freshValue = await factory(ct);
                if (freshValue is not null)
                {
                    await SetL2Async(l2Key, freshValue, l2Ttl ?? _options.L2DefaultTtl, ct);
                    SetL1(l1Key, freshValue, l1Ttl ?? _options.L1DefaultTtl);
                }
                return freshValue;
            }, LazyThreadSafetyMode.ExecutionAndPublication));

        try { return await lazy.Value; }
        finally { _inFlight.TryRemove(key, out _); }
    }

    public async Task InvalidateAsync(TKey key, CancellationToken ct = default)
    {
        _l1Cache.Remove(GetL1Key(key));
        await _l2Cache.KeyDeleteAsync(GetL2Key(key));
        await _subscriber.PublishAsync(_options.InvalidationChannel, key.ToString());
    }
}
```

## Stampede Protection — Single-Flight

```csharp
// ConcurrentDictionary<Key, Lazy<Task<TValue?>>> _inFlight

var lazy = _inFlight.GetOrAdd(key, _ => new Lazy<Task<TValue?>>(
    async () => { /* expensive fetch */ },
    LazyThreadSafetyMode.ExecutionAndPublication));

// Multiple callers get SAME Lazy<T> → only ONE factory execution
var result = await lazy.Value; // Others wait here
_inFlight.TryRemove(key, out _);
```

**Without protection:** 1000 concurrent requests → 1000 DB calls
**With protection:** 1000 concurrent requests → 1 DB call, 999 wait on `Lazy.Value`

## Pub/Sub Invalidation

```csharp
// Publisher (StreamProcessor after writing to ClickHouse/ScyllaDB)
await _subscriber.PublishAsync("clovis:cache:invalidation", "account:acc-123");

// Subscriber (all service instances)
await _subscriber.SubscribeAsync("clovis:cache:invalidation", (channel, message) =>
{
    var key = message.ToString();
    if (key is TKey typedKey)
    {
        _l1Cache.Remove(GetL1Key(typedKey));
        _invalidations.Add(1, new("key_type", typeof(TKey).Name));
    }
});
```

## Idempotency Service — Atomic Lua

```csharp
public sealed class RedisIdempotencyService : IDisposable
{
    private readonly LuaScript _acquireScript = LuaScript.Prepare(@"
        local key = KEYS[1]
        local inProgress = ARGV[1]
        local ttlMs = tonumber(ARGV[2])
        local result = redis.call('SET', key, inProgress, 'PX', ttlMs, 'NX')
        return result
    ");

    private readonly LuaScript _completeScript = LuaScript.Prepare(@"
        local key = KEYS[1]
        local receipt = ARGV[1]
        local ttlMs = tonumber(ARGV[2])
        redis.call('SET', key, receipt, 'PX', ttlMs)
        return 1
    ");

    public async Task<(bool Success, string? ReceiptJson)> TryAcquireAsync(
        IdempotencyKey key, TimeSpan? inProgressTtl = null, CancellationToken ct = default)
    {
        var redisKey = $"{_options.KeyPrefix}{key.Value}";
        var result = await _database.ScriptEvaluateAsync(_acquireScript,
            new { key = (RedisKey)redisKey, inProgress = "__IN_PROGRESS__", ttlMs = inProgressMs });

        if ((bool)result!) return (true, null); // Acquired

        var existing = await _database.StringGetAsync(redisKey);
        if (existing.IsNullOrEmpty) return (false, null); // Race

        if (existing.ToString() == "__IN_PROGRESS__") 
            return (false, null); // In-flight (409 Conflict)

        return (false, existing.ToString()); // Replay (200 OK with receipt)
    }

    public async Task CompleteAsync(IdempotencyKey key, string receiptJson, TimeSpan? ttl = null)
    {
        await _database.ScriptEvaluateAsync(_completeScript, 
            new { key = (RedisKey)$"{_options.KeyPrefix}{key.Value}", receipt = receiptJson, ttlMs = ttlMs });
    }
}
```

**States:**
1. **Not exists** → `SET NX PX` → Acquired (process, then Complete)
2. **`__IN_PROGRESS__`** → In-flight (return 409 Conflict)
3. **Receipt JSON** → Replay (return 200 OK with receipt)

## What's Next

[Part 6: Idempotency at the Edge — Atomic Redis Lua SET NX PX](series-1-building-microservices/06-idempotency-at-the-edge.md) — Deep dive into the idempotency barrier at the API Gateway with 24-hour replay guarantee.