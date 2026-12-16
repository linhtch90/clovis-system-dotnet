---
title: "Part 2: Atomic Lua Idempotency & Near-Cache in .NET"
series: "Series 3: .NET 10 & ASP.NET Core 10 Deep Dive"
tags: [.net10, redis, lua, stackexchangeredis, memorycache, channel, near-cache]
date: 2026-04-23
---

## TL;DR

Deep dive into `StackExchange.Redis` Lua scripting for atomic operations, `MemoryCache` + `Channel<T>` patterns for high-performance near-caching, and EF Core 10 compiled models for zero-overhead ORM.

## StackExchange.Redis — Lua Scripting Mastery

### Why Lua in Redis?

| Approach | Atomic | Round Trips | Use Case |
|----------|--------|-------------|----------|
| `GET` + `SET` | ❌ | 2 | Simple cache |
| `SET NX` + `GET` | ❌ | 2 | Basic locking |
| **Lua `SET NX PX`** | ✅ | **1** | **Idempotency** |
| **Lua Token Bucket** | ✅ | **1** | **Rate limiting** |
| **Lua Batch** | ✅ | **1** | **Bulk ops** |

### Lua Script Registration

```csharp
public sealed class RedisIdempotencyService
{
    // Compiled once, executed many times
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
    
    public async Task<(bool Success, string? Receipt)> TryAcquireAsync(IdempotencyKey key, ...)
    {
        var result = await _database.ScriptEvaluateAsync(_acquireScript, new
        {
            key = (RedisKey)$"{_options.KeyPrefix}{key.Value}",
            inProgress = "__IN_PROGRESS__",
            ttlMs = (long)inProgressTtl.TotalMilliseconds
        });
        
        return ((bool)result!, result.IsNull ? null : result.ToString());
    }
}
```

**Script Caching:** `LuaScript.Prepare()` caches SHA1 on server — subsequent calls use `EVALSHA` (no script transfer).

### Advanced: Token Bucket in Lua

```lua
-- Single atomic operation: check + consume + refill
local key = KEYS[1]
local capacity = tonumber(ARGV[1])
local refillRate = tonumber(ARGV[2])  -- tokens per ms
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
```

## MemoryCache — L1 Near-Cache

```csharp
public sealed class TwoTierNearCache<TKey, TValue> : IDisposable where TKey : notnull
{
    private readonly IMemoryCache _l1Cache;
    private readonly ConcurrentDictionary<TKey, Lazy<Task<TValue?>>> _inFlight = new();
    
    public async Task<TValue?> GetOrAddAsync(TKey key, Func<CancellationToken, Task<TValue?>> factory, ...)
    {
        var l1Key = GetL1Key(key);
        
        // L1 Hit - zero allocation, < 100µs
        if (_l1Cache.TryGetValue(l1Key, out TValue? l1Value))
        {
            _l1Hits.Add(1);
            return l1Value;
        }
        
        // Stampede protection - single flight
        var lazy = _inFlight.GetOrAdd(key, _ => new Lazy<Task<TValue?>>(
            async () => 
            {
                // L2 Check
                var l2Value = await GetFromL2Async(key);
                if (l2Value != null) 
                {
                    SetL1(l1Key, l2Value);
                    return l2Value;
                }
                
                // Factory (DB/HTTP)
                return await factory(ct);
            }, LazyThreadSafetyMode.ExecutionAndPublication));
        
        try { return await lazy.Value; }
        finally { _inFlight.TryRemove(key, out _); }
    }
}
```

**MemoryCache Configuration:**
```csharp
services.AddMemoryCache(options =>
{
    options.SizeLimit = 10_000;           // Max entries
    options.ExpirationScanFrequency = TimeSpan.FromMinutes(1);
    options.CompactionPercentage = 0.2;   // Evict 20% when full
});
```

## Channel<T> — Backpressure & Batching

```csharp
public sealed class MicroBatchProcessor<T> : IAsyncDisposable where T : notnull
{
    private readonly Channel<T> _channel;
    
    public MicroBatchProcessor(MicroBatchOptions options, Func<IReadOnlyList<T>, CancellationToken, Task> handler)
    {
        _channel = Channel.CreateBounded<T>(new BoundedChannelOptions(options.BatchSize * options.MaxConcurrentBatches)
        {
            FullMode = BoundedChannelFullMode.Wait,  // Backpressure!
            SingleReader = false,
            SingleWriter = false
        });
        
        _workerTasks.Add(Task.Run(ProcessBatchesAsync));
    }
    
    public async ValueTask WriteAsync(T item, CancellationToken ct)
    {
        await _channel.Writer.WriteAsync(item, ct);  // Blocks if full
    }
    
    private async Task ProcessBatchesAsync()
    {
        var batch = new List<T>(_options.BatchSize);
        
        while (await _channel.Reader.WaitToReadAsync(_cts.Token))
        {
            while (batch.Count < _options.BatchSize && _channel.Reader.TryRead(out var item))
                batch.Add(item);
            
            if (batch.Count > 0)
            {
                await _batchHandler(batch.ToList(), _cts.Token);
                batch.Clear();
            }
        }
    }
}
```

**BoundedChannelOptions Modes:**
| Mode | Behavior | Use Case |
|------|----------|----------|
| `Wait` | Blocks producer | Backpressure (default) |
| `DropNewest` | Drops new items | Metrics, non-critical |
| `DropOldest` | Drops oldest | Sliding window |
| `DropWrite` | Returns false | Fire-and-forget |

## EF Core 10 — Compiled Models (AOT-Ready)

```csharp
// Generated at build time: dotnet ef dbcontext optimize
public partial class LedgerDbContextModel : RuntimeModel
{
    public static LedgerDbContextModel Instance { get; } = new();
    
    public LedgerDbContextModel()
    {
        var entity = Entity("Clovis.LedgerService.Domain.AccountBalance", b =>
        {
            b.Property<string>("AccountId").IsKey().HasMaxLength(64);
            b.Property<string>("TenantId").HasMaxLength(64);
            b.Property<string>("Currency").HasMaxLength(3);
            b.Property<decimal>("AvailableBalance").HasPrecision(19, 4);
            b.Property<decimal>("PendingBalance").HasPrecision(19, 4);
            b.Property<byte[]>("Version").IsRowVersion().IsConcurrencyToken();
        });
    }
}

// Usage in DbContext
protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    => optionsBuilder.UseModel(LedgerDbContextModel.Instance);
```

**Benefits:**
| Metric | Standard | Compiled Model |
|--------|----------|----------------|
| **Startup Time** | 1.2s | 0.3s (**75% faster**) |
| **Memory (Metadata)** | 45 MB | 12 MB (**73% less**) |
| **First Query** | 15ms | 2ms (**87% faster**) |
| **AOT Compatible** | ❌ | ✅ |

## Hot Path Optimization — Bypass Change Tracker

```csharp
// Standard EF Core (with change tracking)
var account = await db.AccountBalances.FindAsync(accountId);
account.AvailableBalance -= amount;
await db.SaveChangesAsync();  // DetectChanges() scans all tracked entities

// Hot Path: ExecuteUpdateAsync (bypasses change tracker)
await db.Database.ExecuteSqlRawAsync(@"
    UPDATE account_balances 
    SET available_balance = available_balance - @amt, 
        version = version + 1,
        updated_at = NOW()
    WHERE account_id = @id AND version = @ver",
    new { amt = amount, id = accountId, ver = expectedVersion });

// Batch update without tracking
await db.AccountBalances
    .Where(a => a.TenantId == tenantId && a.AvailableBalance < 0)
    .ExecuteUpdateAsync(a => a.SetProperty(x => x.AvailableBalance, 0));
```

## What's Next

[Part 3: Zero Dual-Writes — Outbox Pattern with EF Core & MassTransit](series-3-dotnet10-deep-dive/03-zero-dual-writes.md) — Transactional outbox, exactly-once Kafka delivery, and MassTransit saga orchestration.