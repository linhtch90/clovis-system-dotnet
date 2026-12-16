---
title: "Part 6: Idempotency at the Edge — Atomic Redis Lua SET NX PX"
series: "Series 1: Building .NET Microservices from Scratch"
tags: [.net10, idempotency, redis, lua, api-gateway, exactly-once, fault-tolerance]
date: 2026-02-19
---

# Idempotency at the Edge — Atomic Redis Lua SET NX PX

## TL;DR

Implement atomic idempotency at the API Gateway using Redis Lua scripts (`SET NX PX`) with 24-hour receipt replay, in-flight conflict detection (409), and zero dual-write risk. This post covers the theoretical foundations of idempotency, the state machine, the complete .NET 10 implementation, and operational trade-offs.

**Reproducible at:** [`release-v1.0.0`](https://github.com/linhtch90/clovis-system-dotnet/releases/tag/v1.0.0)

---

## 1. Problem Statement

![Idempotency Pipeline — Client Retry Flow](../../diagrams/idempotency-pipeline.svg)

In distributed systems, network failures and client retries are inevitable. A client posts a transaction, the server processes it, but the response is lost. The client retries. Without idempotency, the server processes the same transaction twice — a **double charge** in a financial system.

Each service in the pipeline adds its own concern:

| Service | Concern |
|---------|---------|
| **Edge Gateway** | Rate limiting: 1000/min per tenant |
| **Ingestion Service** | Idempotency barrier via Redis Lua `SET NX PX` |
| **Risk Engine** | StructuredTaskScope: 3 parallel checks with 25ms deadline |
| **Ledger Service** | Optimistic locking + transactional outbox |

**Idempotency** means: processing the same request multiple times produces the same result as processing it once. In Clovis, we enforce this at the Edge Gateway using an `Idempotency-Key` header and Redis-backed state.

---

## 2. Theoretical Foundations

### 2.1 Idempotency vs. Exactly-Once

| Guarantee | Definition | Achievable? |
|-----------|------------|-------------|
| **At-least-once** | Request processed ≥ 1 time | Yes (easy with retries) |
| **At-most-once** | Request processed ≤ 1 time | Yes (with deduplication) |
| **Exactly-once** | Request processed = 1 time | **No** — not achievable in distributed systems |

**Key insight:** "Exactly-once" is impossible in distributed systems (it violates the CAP theorem under partitions). Instead, Clovis achieves **at-least-once delivery + idempotent processing = exactly-once effect**.

### 2.2 Why Redis Lua?

| Approach | Atomic? | Round Trips | Race Risk | Complexity |
|----------|---------|-------------|-----------|------------|
| `GET` + `SET` | ❌ No | 2 | High (check-then-act) | Low |
| `SET NX` + `GET` | ❌ No | 2 | High | Low |
| Redis Transaction (`MULTI`/`EXEC`) | ⚠️ Partial | 2 | Medium (no rollback) | Medium |
| **Lua `SET NX PX`** | ✅ Yes | **1** | **None** | Medium |

Lua scripts execute atomically in Redis — Redis guarantees no other command can interleave during script execution. This eliminates the check-then-act race condition inherent in multi-command approaches.

---

## 3. State Machine

The idempotency key transitions through four states:

![Idempotency State Machine](../../diagrams/idempotency-state-machine.svg)

| State | Meaning | Client Response |
|-------|---------|-----------------|
| **NOT EXISTS** | Key never seen | Process request (202 Accepted) |
| **IN_PROGRESS** | Request being processed | Return 409 Conflict (in-flight) |
| **SUCCESS** | Request completed, receipt cached | Return 200 OK with receipt (replay) |
| **RECEIPT** | 24-hour TTL receipt | Idempotent replay on retry |

### 3.1 State Transitions

1. **NOT EXISTS → IN_PROGRESS:** `SET NX PX` with TTL (5 minutes). Returns `OK` if acquired, `nil` if not.
2. **IN_PROGRESS → SUCCESS:** `SET` receipt with TTL (24 hours). Returns `1`.
3. **IN_PROGRESS → NOT EXISTS:** 5-minute TTL expires (crashed request, allows retry).
4. **Any state → RECEIPT:** Client retries with same key, finds receipt, replays.

---

## 4. Complete .NET 10 Implementation

### 4.1 Redis Idempotency Service

```csharp
public sealed class RedisIdempotencyService : IDisposable
{
    private readonly IDatabase _database;
    private readonly IdempotencyOptions _options;
    private readonly LuaScript _acquireScript;
    private readonly LuaScript _completeScript;
    private readonly Meter _meter;
    private readonly Counter<long> _acquired;
    private readonly Counter<long> _replayed;
    private readonly Counter<long> _conflicted;

    public RedisIdempotencyService(IDatabase database, IdempotencyOptions options, Meter meter)
    {
        _database = database;
        _options = options;
        _meter = meter;

        _acquired = _meter.CreateCounter<long>("clovis.idempotency.acquired");
        _replayed = _meter.CreateCounter<long>("clovis.idempotency.replayed");
        _conflicted = _meter.CreateCounter<long>("clovis.idempotency.conflicted");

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
    }

    public async Task<(bool Acquired, string? ReceiptJson)> TryAcquireAsync(
        IdempotencyKey key,
        TimeSpan? inProgressTtl = null,
        CancellationToken ct = default)
    {
        var redisKey = $"{_options.KeyPrefix}{key.Value}";
        var ttlMs = (int)(inProgressTtl ?? _options.InProgressTtl).TotalMilliseconds;

        var result = await _database.ScriptEvaluateAsync(
            _acquireScript,
            new { key = (RedisKey)redisKey, inProgress = "__IN_PROGRESS__", ttlMs });

        if ((bool)result!)
        {
            _acquired.Add(1);
            return (true, null); // Acquired — proceed with processing
        }

        // Key exists — determine if in-flight or completed
        var existing = await _database.StringGetAsync(redisKey);

        if (existing.IsNullOrEmpty)
        {
            // Race condition: key expired between SET NX and GET
            _conflicted.Add(1);
            return (false, null);
        }

        var existingStr = existing.ToString();

        if (existingStr == "__IN_PROGRESS__")
        {
            // In-flight — another caller is processing this request
            _conflicted.Add(1);
            return (false, null); // Return 409 Conflict
        }

        // Completed — replay the cached receipt
        _replayed.Add(1);
        return (false, existingStr); // Return 200 OK with receipt
    }

    public async Task CompleteAsync(
        IdempotencyKey key,
        string receiptJson,
        TimeSpan? ttl = null,
        CancellationToken ct = default)
    {
        var redisKey = $"{_options.KeyPrefix}{key.Value}";
        var ttlMs = (int)(ttl ?? _options.ReceiptTtl).TotalMilliseconds;

        await _database.ScriptEvaluateAsync(
            _completeScript,
            new { key = (RedisKey)redisKey, receipt = receiptJson, ttlMs });
    }

    public void Dispose()
    {
        _acquired.Dispose();
        _replayed.Dispose();
        _conflicted.Dispose();
    }
}
```

### 4.2 Idempotency Barrier in Ingestion Service

```csharp
public async Task<TransactionReceipt> ExecuteAsync(
    TransactionCommand command,
    IdempotencyKey? idempotencyKey,
    CancellationToken ct)
{
    if (idempotencyKey.HasValue)
    {
        var (acquired, receiptJson) = await _idempotencyService.TryAcquireAsync(idempotencyKey.Value);

        if (!acquired && receiptJson != null)
        {
            // Replay: return cached receipt
            return JsonSerializer.Deserialize<TransactionReceipt>(receiptJson)!
                with { IdempotentReplay = true };
        }

        if (!acquired && receiptJson == null)
        {
            // In-flight conflict — another caller processing same key
            throw new DuplicateInFlightException(idempotencyKey.Value.Value);
        }
    }

    // Process normally
    var receipt = await ProcessTransactionAsync(command);

    if (idempotencyKey.HasValue)
    {
        await _idempotencyService.CompleteAsync(
            idempotencyKey.Value,
            JsonSerializer.Serialize(receipt));
    }

    return receipt;
}
```

### 4.3 Edge Gateway Integration

The `Idempotency-Key` header is extracted at the gateway and propagated via `AsyncLocal<RequestContext>`:

```csharp
public sealed class CorrelationMiddleware
{
    private readonly RequestDelegate _next;

    public async Task InvokeAsync(HttpContext context, RequestContextHolder contextHolder)
    {
        var idempotencyKeyHeader = context.Request.Headers["Idempotency-Key"].FirstOrDefault();

        contextHolder.Current = new RequestContext
        {
            CorrelationId = context.Request.Headers["X-Correlation-Id"].FirstOrDefault()
                ?? Guid.NewGuid().ToString("N"),
            IdempotencyKey = idempotencyKeyHeader is { Length: > 0 }
                ? new IdempotencyKey(idempotencyKeyHeader)
                : (IdempotencyKey?)null,
            TenantId = context.Request.Headers["X-Tenant-Id"].FirstOrDefault()
        };

        await _next(context);
    }
}
```

---

## 5. HTTP Response Contract

| Scenario | Status | Response Body | IdempotentReplay |
|----------|--------|---------------|------------------|
| First request | `202 Accepted` | Receipt | `false` |
| Retry (in-flight, < 5 min) | `409 Conflict` | `{"type": "duplicate-in-flight", ...}` | `false` |
| Retry (completed, < 24 hr) | `200 OK` | Receipt | `true` |
| Retry (expired, > 24 hr) | `202 Accepted` | New receipt | `false` |

```json
{
  "transactionId": "c4b1e8f0-9a12-4d3b-8e21-7a91bc0219ab",
  "correlationId": "8f19d02a-4c11-4b90-9d1a-3b7e2f8a1029",
  "tenantId": "tenant-acme",
  "accountId": "acc-customer-101",
  "amount": 149.99,
  "currency": "USD",
  "status": "ApprovedAndCommitted",
  "riskScore": 0.0415,
  "idempotentReplay": false,
  "processingMillis": 6,
  "processedAt": "2026-12-06T12:00:00.123Z"
}
```

---

## 6. Trade-Off Analysis

| Design Decision | Alternative Considered | Why Chosen |
|-----------------|----------------------|------------|
| **Redis Lua `SET NX PX`** | `GET` + `SET` (two commands) | Atomicity eliminates check-then-act race |
| **5-minute in-flight TTL** | 30 seconds | Allows slow transactions to complete without premature expiry |
| **24-hour receipt TTL** | 1 hour | Covers typical retry windows (client, circuit breaker, human) |
| **409 Conflict on in-flight** | Queue and wait | Prevents head-of-line blocking; client decides retry strategy |
| **No distributed lock** | Redlock / fencing tokens | Lua atomicity is sufficient; Redlock adds complexity without safety benefit |

---

## 7. Production Considerations

1. **TTL tuning:** The 5-minute in-flight TTL should exceed your P99 processing latency by 5×. If requests regularly exceed 5 minutes, increase it — but don't make it too long or stale keys accumulate.
2. **Receipt TTL:** 24 hours covers client retries, circuit breaker backoff, and human intervention. Adjust based on your retry policy.
3. **Memory pressure:** Idempotency keys accumulate in Redis. Monitor `used_memory` and consider key eviction policies (`volatile-lru`).
4. **Key design:** Use semantically meaningful keys (`checkout:{orderId}`) rather than random UUIDs to enable idempotent retries across clients.
5. **Monitoring:** Track `clovis.idempotency.acquired`, `clovis.idempotency.replayed`, `clovis.idempotency.conflicted` — a spike in conflicts indicates retry storms.

---

## 8. Further Reading

| Resource | Type | Relevance |
|----------|------|-----------|
| [Idempotency Patterns](https://enterprisepatterns.com/idempotency/) — Enterprise Integration Patterns | Reference | Idempotent receiver pattern |
| [Redis Lua Scripting](https://redis.io/docs/manual/programmability/lua-intro/) — Redis Docs | Reference | Atomic script execution |
| [Designing Data-Intensive Applications](https://dataintensive.net/) — Kleppmann, Ch. 5 | Book | Replication, consistency, exactly-once semantics |
| [Release It!](https://pragprog.com/titles/nere2/) — Nygard, Ch. 9 | Book | Stability patterns, timeouts, retries |

---

## 9. Related Topics

- [Part 5: Two-Tier Near-Cache](05-two-tier-cache.md) — MemoryCache + Redis + Pub/Sub used by the idempotency service
- [Part 7: Transactional Outbox](07-transactional-outbox.md) — Zero dual-write event publishing (complementary to idempotency)
- [Part 8: API Gateway — YARP + Rate Limiting](08-api-gateway.md) — Where idempotency is enforced at the edge
- [Series 2 Part 4: Distributed Reliability Without 2PC](../series-2-fintech-architecture/04-distributed-reliability.md) — Outbox pattern, saga, eventual consistency

---

## What's Next

[Part 7: Transactional Outbox — EF Core + MassTransit, Zero Dual-Write](07-transactional-outbox.md) — Zero dual-write event publishing with EF Core transactional outbox, MassTransit integration, and `FOR UPDATE SKIP LOCKED` relay.