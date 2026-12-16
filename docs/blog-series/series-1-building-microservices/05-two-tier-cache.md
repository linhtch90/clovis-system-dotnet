---
title: "Part 5: Two-Tier Near-Cache — MemoryCache + Redis + Pub/Sub Invalidation"
series: "Series 1: Building .NET Microservices from Scratch"
tags: [.net10, caching, memorycache, redis, pubsub, near-cache, stampede-protection, performance]
date: 2026-02-12
---

# Two-Tier Near-Cache — MemoryCache + Redis + Pub/Sub Invalidation

## TL;DR

Build a high-performance two-tier near-cache (`TwoTierNearCache<T>`) with L1 `MemoryCache` (< 100µs), L2 Redis (~1-2ms), single-flight stampede protection, and Redis Pub/Sub invalidation for cluster-wide coherence. This post covers cache hierarchy design, stampede protection, invalidation strategies, and production tuning.

**Reproducible at:** [`release-v1.0.0`](https://github.com/linhtch90/clovis-system-dotnet/releases/tag/v1.0.0)

---

## 1. Problem Statement

Financial services need sub-millisecond reads for frequently-accessed data (account balances, risk rules, merchant configurations). A single Redis round-trip (~1-2ms) is acceptable but adds up across a 15ms P99 budget. A local `MemoryCache` is < 100µs but doesn't scale across instances. The solution is a **two-tier near-cache**:

- **L1:** `MemoryCache` — in-process, < 100µs, no serialization
- **L2:** Redis — distributed, ~1-2ms, shared across instances
- **Invalidation:** Redis Pub/Sub — cluster-wide L1 eviction on writes

![Two-Tier Cache Architecture](../../diagrams/two-tier-cache.svg)

---

## 2. Cache Hierarchy Design

### 2.1 Why Two Tiers?

| Tier | Location | Latency | Capacity | Coherence | Use Case |
|------|----------|---------|----------|-----------|----------|
| **L1** | In-process (`MemoryCache`) | < 100µs | Limited (RAM) | Per-instance | Hot data, per-instance state |
| **L2** | Distributed (Redis) | ~1-2ms | Large (RAM+SSD) | Cluster-wide | Warm data, cross-instance sharing |
| **DB** | PostgreSQL / ScyllaDB | ~5-10ms | Unlimited | Source of truth | Cold data, durable storage |

**Key principle:** L1 absorbs the majority of reads (90%+ hit rate for hot data), L2 handles L1 misses efficiently, and the database is only hit on L2 misses.

### 2.2 Hit Rate Math

Using Little's Law principles for cache sizing:

```
L1 Hit Rate = 1 - (L1 Misses / Total Requests)
L2 Hit Rate = 1 - (L2 Misses / L1 Misses)
Effective Latency = L1HitRate × L1Latency + L1MissRate × L2HitRate × L2Latency + L1MissRate × L2MissRate × DBLatency
```

With a 95% L1 hit rate and 90% L2 hit rate:

```
Effective Latency = 0.95 × 0.1ms + 0.05 × 0.90 × 1.5ms + 0.05 × 0.10 × 8ms
                  = 0.095ms + 0.068ms + 0.04ms
                  = 0.203ms
```

**Sub-millisecond effective latency** even though L2 and DB are slower — because most requests never reach them.

---

## 3. Complete .NET 10 Implementation

### 3.1 TwoTierNearCache<TKey, TValue>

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

    public TwoTierNearCache(
        IMemoryCache l1Cache,
        IDatabase l2Cache,
        ISubscriber subscriber,
        TwoTierCacheOptions options,
        Meter meter)
    {
        _l1Cache = l1Cache;
        _l2Cache = l2Cache;
        _subscriber = subscriber;
        _options = options;
        _meter = meter;

        _l1Hits = _meter.CreateCounter<long>("clovis.cache.l1_hits");
        _l1Misses = _meter.CreateCounter<long>("clovis.cache.l1_misses");
        _l2Hits = _meter.CreateCounter<long>("clovis.cache.l2_hits");
        _l2Misses = _meter.CreateCounter<long>("clovis.cache.l2_misses");
        _invalidations = _meter.CreateCounter<long>("clovis.cache.invalidations");
        _stampedeCoalesced = _meter.CreateCounter<long>("clovis.cache.stampede_coalesced");

        // Subscribe to invalidation channel
        _subscriber.SubscribeAsync(_options.InvalidationChannel, (channel, message) =>
        {
            var key = message.ToString();
            if (key is TKey typedKey)
            {
                _l1Cache.Remove(GetL1Key(typedKey));
                _invalidations.Add(1, new KeyValuePair<string, object?>("key_type", typeof(TKey).Name));
            }
        });
    }

    public async Task<TValue?> GetOrAddAsync(
        TKey key,
        Func<CancellationToken, Task<TValue?>> factory,
        TimeSpan? l1Ttl = null,
        TimeSpan? l2Ttl = null,
        CancellationToken ct = default)
    {
        var l1Key = GetL1Key(key);
        var l2Key = GetL2Key(key);

        // L1 Hit — fastest path, < 100µs
        if (_l1Cache.TryGetValue(l1Key, out TValue? l1Value))
        {
            _l1Hits.Add(1);
            return l1Value;
        }
        _l1Misses.Add(1);

        // Single-flight stampede protection
        // Multiple concurrent callers for the same key share ONE Lazy<Task>
        var lazy = _inFlight.GetOrAdd(key, _ => new Lazy<Task<TValue?>>(
            async () =>
            {
                // L2 Check — ~1-2ms
                var l2Value = await GetFromL2Async(l2Key, ct);
                if (l2Value is not null)
                {
                    _l2Hits.Add(1);
                    SetL1(l1Key, l2Value, l1Ttl ?? _options.L1DefaultTtl);
                    return l2Value;
                }

                _l2Misses.Add(1);

                // Factory — DB/HTTP call, ~5-10ms
                var freshValue = await factory(ct);
                if (freshValue is not null)
                {
                    await SetL2Async(l2Key, freshValue, l2Ttl ?? _options.L2DefaultTtl, ct);
                    SetL1(l1Key, freshValue, l1Ttl ?? _options.L1DefaultTtl);
                }
                return freshValue;
            }, LazyThreadSafetyMode.ExecutionAndPublication));

        try
        {
            return await lazy.Value;
        }
        finally
        {
            _inFlight.TryRemove(key, out _);
        }
    }

    public async Task InvalidateAsync(TKey key, CancellationToken ct = default)
    {
        // Remove from L1 on this instance
        _l1Cache.Remove(GetL1Key(key));

        // Remove from L2
        await _l2Cache.KeyDeleteAsync(GetL2Key(key));

        // Publish invalidation to all other instances via Redis Pub/Sub
        await _subscriber.PublishAsync(RedisChannel.Literal(_options.InvalidationChannel), key.ToString());

        _invalidations.Add(1);
    }

    private string GetL1Key(TKey key) => $"l1:{key}";
    private string GetL2Key(TKey key) => $"{_options.KeyPrefix}{key}";

    private async Task<TValue?> GetFromL2Async(string l2Key, CancellationToken ct)
    {
        var json = await _l2Cache.StringGetAsync(l2Key);
        if (json.IsNullOrEmpty) return default;
        return JsonSerializer.Deserialize<TValue?>(json);
    }

    private async Task SetL2Async(string l2Key, TValue? value, TimeSpan ttl, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(value);
        await _l2Cache.StringSetAsync(l2Key, json, ttl);
    }

    private void SetL1(string l1Key, TValue? value, TimeSpan ttl)
    {
        _l1Cache.Set(l1Key, value, ttl);
    }

    public void Dispose()
    {
        _l1Hits.Dispose();
        _l1Misses.Dispose();
        _l2Hits.Dispose();
        _l2Misses.Dispose();
        _invalidations.Dispose();
        _stampedeCoalesced.Dispose();
        _cts.Dispose();
    }
}
```

---

## 4. Stampede Protection — Single-Flight

### 4.1 The Problem

Without protection, a cache miss under high concurrency creates a **cache stampede**:

```
1000 concurrent requests → Key not in L1 → 1000 L2 misses → 1000 DB calls
```

This can overwhelm the database and defeat the purpose of caching.

### 4.2 The Solution: Single-Flight with `Lazy<Task>`

![Two-Tier Cache Architecture](../../diagrams/two-tier-cache.svg)

```csharp
// ConcurrentDictionary<Key, Lazy<Task<TValue?>>> _inFlight

var lazy = _inFlight.GetOrAdd(key, _ => new Lazy<Task<TValue?>>(
    async () => { /* expensive fetch */ },
    LazyThreadSafetyMode.ExecutionAndPublication));

// Multiple callers get the SAME Lazy<T> → only ONE factory execution
var result = await lazy.Value; // Others wait here
_inFlight.TryRemove(key, out _);
```

| Scenario | Without Protection | With Single-Flight |
|----------|-------------------|-------------------|
| 1000 concurrent requests, key missing | 1000 DB calls | **1 DB call** |
| Memory pressure | 1000 concurrent tasks | **1 task, 999 waiters** |
| DB load | Spikes on cache miss | **Flat — one fetch per miss** |

---

## 5. Pub/Sub Invalidation

When data changes (e.g., account balance updated), all service instances must evict their L1 caches:

```csharp
// Publisher — called after writing to database
await _subscriber.PublishAsync(
    RedisChannel.Literal(_options.InvalidationChannel),
    key.ToString());

// Subscriber — all service instances listen
await _subscriber.SubscribeAsync(_options.InvalidationChannel, (channel, message) =>
{
    var key = message.ToString();
    if (key is TKey typedKey)
    {
        _l1Cache.Remove(GetL1Key(typedKey));
        _invalidations.Add(1);
    }
});
```

**Invalidation flow:**

![Two-Tier Cache Architecture](../../diagrams/two-tier-cache.svg)

1. Writer updates database + L2 Redis
2. Writer publishes invalidation to Redis Pub/Sub channel
3. All service instances receive the message
4. Each instance evicts the key from its L1 `MemoryCache`
5. Next read for that key → L1 miss → L2 hit → repopulate L1

---

## 6. Trade-Off Analysis

| Design Decision | Alternative Considered | Why Chosen |
|-----------------|----------------------|------------|
| **MemoryCache (L1)** | `ConcurrentDictionary` | Built-in TTL, eviction policies, memory limits |
| **Redis Pub/Sub** | Polling / database triggers | Push-based, near real-time, no polling overhead |
| **Single-flight (`Lazy<Task>`)** | SemaphoreSlim per key | Simpler, no lock management, automatic cleanup |
| **L2 TTL: 1 hour** | No TTL (invalidate only) | TTL prevents stale data if invalidation message is lost |
| **L1 TTL: 5 minutes** | Match L2 TTL | Shorter L1 TTL forces periodic re-validation |

---

## 7. Production Considerations

1. **L1 memory limit:** Configure `IMemoryCache` with a size limit. Unbounded MemoryCache can cause OOM:
   ```csharp
   services.AddMemoryCache(options =>
   {
       options.SizeLimit = 1000; // Max entries
       options.ExpirationScanFrequency = TimeSpan.FromMinutes(1);
   });
   ```

2. **Cache key design:** Use deterministic, hierarchical keys: `clovis:cache:account:acc-123` rather than random UUIDs. This enables pattern-based invalidation.

3. **Stampede cleanup:** Remove `_inFlight` entries after completion (in the `finally` block) to prevent dictionary growth.

4. **Pub/Sub reliability:** Redis Pub/Sub is fire-and-forget. If an instance is temporarily disconnected, it misses invalidations. Mitigate with shorter L1 TTL (5 minutes) so stale data self-heals.

5. **Monitoring:** Track `clovis.cache.l1_hits`, `clovis.cache.l1_misses`, `clovis.cache.l2_hits`, `clovis.cache.l2_misses`, `clovis.cache.invalidations`. A falling L1 hit rate indicates either changing access patterns or undersized L1.

---

## 8. Further Reading

| Resource | Type | Relevance |
|----------|------|-----------|
| [Cache Aside Pattern](https://learn.microsoft.com/en-us/azure/architecture/patterns/cache-aside) — Microsoft | Reference | Cache-aside pattern definition |
| [Redis Pub/Sub](https://redis.io/docs/manual/pubsub/) — Redis Docs | Reference | Pub/sub semantics and limitations |
| [Designing Data-Intensive Applications](https://dataintensive.net/) — Kleppmann, Ch. 3 | Book | Storage, indexing, caching strategies |
| [MemoryCache Documentation](https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.caching.memory.memorycache) | Reference | .NET in-process cache API |

---

## 9. Related Topics

- [Part 6: Idempotency at the Edge](06-idempotency-at-the-edge.md) — Uses TwoTierNearCache for idempotency state
- [Series 4 Part 2: Little's Law & USL](series-4-performance-lab/02-littles-law-usl.md) — Connection pool sizing with cache hit rates
- [Series 2 Part 2: Latency Budgets](../series-2-fintech-architecture/02-latency-budgets.md) — Cache latency in the 15ms P99 budget

---

## What's Next

[Part 6: Idempotency at the Edge — Atomic Redis Lua SET NX PX](06-idempotency-at-the-edge.md) — Deep dive into idempotency at the API Gateway using Redis Lua scripts.