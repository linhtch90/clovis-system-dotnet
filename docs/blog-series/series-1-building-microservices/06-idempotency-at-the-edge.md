---
title: "Part 6: Idempotency at the Edge — Atomic Redis Lua SET NX PX"
series: "Series 1: Building .NET Microservices from Scratch"
tags: [.net10, idempotency, redis, lua, api-gateway, exactly-once]
date: 2026-02-19
---

## TL;DR

Implement atomic idempotency at the API Gateway using Redis Lua scripts (`SET NX PX`) with 24-hour receipt replay, in-flight conflict detection (409), and zero dual-write risk.

## The Idempotency Problem

```
Client (retry) ──────▶ EdgeGateway ──────▶ Ingestion ──────▶ Risk ──────▶ Ledger
     │                    │                   │              │           │
     │                    │                   │              │           │
     ▼                    ▼                   ▼              ▼           ▼
Idempotency-Key      Rate Limit         Idempotency     Parallel     ACID
checkout-001         1000/min           Barrier         Risk         Commit
```

## Lua Script — Atomic State Machine

```lua
-- Acquire: SET NX PX (atomic check-and-set)
local key = KEYS[1]
local inProgress = ARGV[1]
local ttlMs = tonumber(ARGV[2])
local result = redis.call('SET', key, inProgress, 'PX', ttlMs, 'NX')
return result
```

```lua
-- Complete: Store receipt with 24hr TTL
local key = KEYS[1]
local receipt = ARGV[1]
local ttlMs = tonumber(ARGV[2])
redis.call('SET', key, receipt, 'PX', ttlMs)
return 1
```

## State Machine

```
                    ┌─────────────────────┐
                    │   Key Not Exists    │
                    └──────────┬──────────┘
                               │ SET NX PX (5min TTL)
                               ▼
                    ┌─────────────────────┐
                    │   IN_PROGRESS       │
                    └──────────┬──────────┘
              ┌───────────────┼───────────────┐
              │               │               │
              ▼               ▼               ▼
       ┌────────────┐  ┌────────────┐  ┌────────────┐
       │  Success   │  │  Failure   │  │  Timeout   │
       │ (Complete) │  │ (Release)  │  │ (5min TTL) │
       └─────┬──────┘  └─────┬──────┘  └─────┬──────┘
             │               │               │
             ▼               ▼               ▼
       ┌─────────────────────────────────────┐
       │         Receipt (24hr TTL)          │
       └─────────────────────────────────────┘
```

## Edge Gateway Integration

```csharp
public sealed class RedisTokenBucketRateLimiter
{
    private readonly LuaScript _tokenBucketScript = LuaScript.Prepare(@"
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

    public async Task<RateLimitResult> TryConsumeAsync(string tenantId, int tokens = 1, ...)
    {
        var result = await _database.ScriptEvaluateAsync(_tokenBucketScript, new
        {
            key = (RedisKey)$"{_options.KeyPrefix}{tenantId}",
            capacity = _options.DefaultPermitLimit,
            refillRate = (double)_options.DefaultPermitLimit / _options.DefaultWindow.TotalSeconds,
            now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            requested = tokens,
            ttl = (int)_options.DefaultWindow.TotalSeconds + 60
        });

        var values = (RedisResult[])result!;
        return new RateLimitResult((bool)values[0], (long)values[1], (long)values[2]);
    }
}
```

## Ingestion Service — Idempotency Barrier

```csharp
public async Task<TransactionReceipt> ExecuteAsync(TransactionCommand command, IdempotencyKey? idempotencyKey, CancellationToken ct)
{
    if (idempotencyKey.HasValue)
    {
        var (acquired, receiptJson) = await _idempotencyService.TryAcquireAsync(idempotencyKey.Value);

        if (!acquired && receiptJson != null)
        {
            // Replay: return cached receipt
            return JsonSerializer.Deserialize<TransactionReceipt>(receiptJson) 
                with { IdempotentReplay = true };
        }

        if (!acquired && receiptJson == null)
        {
            // In-flight conflict
            throw new DuplicateInFlightException(idempotencyKey.Value.Value);
        }
    }

    // Process normally...
    var receipt = await ProcessTransactionAsync(command);

    if (idempotencyKey.HasValue)
    {
        await _idempotencyService.CompleteAsync(idempotencyKey.Value, JsonSerializer.Serialize(receipt));
    }

    return receipt;
}
```

## HTTP Responses

| Scenario | Status | Response |
|----------|--------|----------|
| First request | `202 Accepted` | Receipt with `IdempotentReplay: false` |
| Retry (in-flight) | `409 Conflict` | `{"type": "https://clovis.io/errors/duplicate-in-flight", ...}` |
| Retry (completed) | `200 OK` | Receipt with `IdempotentReplay: true` |

## Why Lua?

| Approach | Atomic? | Latency | Complexity |
|----------|---------|---------|------------|
| `GET` + `SET` | ❌ Race | 2 RTT | Low |
| `SET NX` + `GET` | ❌ Race | 2 RTT | Low |
| **Lua `SET NX PX`** | ✅ Single RTT | 1 RTT | Medium |
| Redis Transactions (MULTI) | ❌ No rollback | 2 RTT | Medium |

**Lua runs atomically in Redis** — no other command can interleave.

## What's Next

[Part 7: Transactional Outbox — EF Core + MassTransit, Zero Dual-Write](series-1-building-microservices/07-transactional-outbox.md) — Zero dual-write event publishing with EF Core transactional outbox, MassTransit integration, and `FOR UPDATE SKIP LOCKED` relay.