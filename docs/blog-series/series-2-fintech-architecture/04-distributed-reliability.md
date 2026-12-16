---
title: "Part 4: Distributed Reliability Without 2PC"
series: "Series 2: Cloud-Native Financial Platform Architecture"
tags: [.net10, distributed-systems, outbox, saga, eventual-consistency, idempotency]
date: 2026-04-02
---

## TL;DR

Achieve distributed reliability without two-phase commit: transactional outbox for event publishing, saga orchestration for long-running workflows, idempotent consumers for exactly-once semantics, and DLQ quarantine for poison pills.

## The 2PC Problem

| Aspect | Two-Phase Commit | Clovis Approach |
|--------|------------------|-----------------|
| **Availability** | Blocks on coordinator failure | No blocking - async relay |
| **Latency** | 2-3 round trips | 1 RTT (outbox write) |
| **Scalability** | Coordinator bottleneck | Partitioned, horizontal |
| **Failure Modes** | Heuristic decisions | Deterministic replay |

## Pattern 1: Transactional Outbox (RPO=0)

```
┌─────────────────────────────────────────────────────────────┐
│                    SINGLE DATABASE TRANSACTION               │
├─────────────────────────────────────────────────────────────┤
│  BEGIN;                                                      │
│  UPDATE account_balances SET amount = amount - 100          │
│     WHERE account_id = 'A' AND version = 5;                 │
│  INSERT INTO ledger_entries (txn_id, account_id, -100...);  │
│  INSERT INTO outbox_events (type, payload, tenant_id...);   │
│  COMMIT;                                                     │
└─────────────────────────────────────────────────────────────┘
                              │
                              ▼
              ┌─────────────────────────────┐
              │     OUTBOX RELAY WORKER      │
              │  (Separate Process/Thread)   │
              ├─────────────────────────────┤
              │  SELECT ... FOR UPDATE       │
              │    SKIP LOCKED               │
              │  LIMIT 100                   │
              ├─────────────────────────────┤
              │  MassTransit → Kafka         │
              │  acks=all, idempotent        │
              ├─────────────────────────────┤
              │  UPDATE outbox_events        │
              │  SET published_at = NOW()    │
              └─────────────────────────────┘
```

**Key Properties:**
- **Zero Data Loss (RPO=0)**: Event staged before commit
- **Exactly-Once**: Kafka `acks=all` + idempotent producer + consumer deduplication
- **Ordering**: Per-partition ordering via `partition_key` (account_id)
- **No Dual-Write**: Business data + event in same ACID transaction

## Pattern 2: Saga Orchestration (EOD Settlement)

```csharp
public class EodSettlementSaga : MassTransitStateMachine<EodSettlementState>
{
    public State Pending { get; }
    public State Calculating { get; }
    public State Reconciling { get; }
    public State Completed { get; }
    public State Failed { get; }

    public EodSettlementSaga()
    {
        InstanceState(x => x.CurrentState);
        
        Initially(
            When(Started)
                .Then(ctx => { ctx.Saga.TenantId = ctx.Message.TenantId; ... })
                .TransitionTo(Pending)
                .Send(new CalculateTotals { TenantId = ctx.Saga.TenantId }));
        
        During(Pending,
            When(Calculated)
                .Then(ctx => { ctx.Saga.TotalVolume = ctx.Message.TotalVolume; ... })
                .TransitionTo(Calculating)
                .Send(new Reconcile { ExpectedVolume = ctx.Saga.ExpectedVolume }));
        
        During(Calculating,
            When(Reconciled)
                .Then(ctx => { ctx.Saga.Discrepancy = ctx.Message.Discrepancy; ... })
                .TransitionTo(Reconciling)
                .Send(new CompleteSettlement()));
        
        DuringAny(
            When(Failed)
                .Then(ctx => ctx.Saga.ErrorMessage = ctx.Message.Error)
                .TransitionTo(Failed));
    }
}
```

**Saga Benefits:**
- **Durable State**: Persisted in PostgreSQL with EF Core
- **Replayable**: Restart from any state after crash
- **Observable**: State transitions visible in DB
- **Compensatable**: Explicit failure handling

## Pattern 3: Idempotent Consumers (Exactly-Once)

```csharp
public class ValidatedTransactionConsumer : IConsumer<ValidatedTransactionEvent>
{
    private readonly TwoTierNearCache<string, string> _processedCache;
    
    public async Task Consume(ConsumeContext<ValidatedTransactionEvent> context)
    {
        var eventId = context.Message.EventId;
        var cacheKey = $"processed:{eventId}";
        
        // Idempotency check (L1 cache first)
        if (await _processedCache.ExistsAsync(cacheKey))
        {
            _logger.LogInformation("Duplicate event skipped: {EventId}", eventId);
            return; // Already processed
        }
        
        try
        {
            await ProcessEvent(context.Message);
            await _processedCache.SetAsync(cacheKey, "1", TimeSpan.FromHours(24));
        }
        catch (Exception ex)
        {
            // Don't mark as processed - allow retry
            throw;
        }
    }
}
```

**Consumer Deduplication:**
- **Window**: 24-hour deduplication (configurable)
- **Storage**: Two-tier cache (Memory + Redis)
- **At-Least-Once → Exactly-Once**: Idempotency key + deduplication

## Pattern 4: DLQ Quarantine (Poison Pill Isolation)

```
┌─────────────────────────────────────────────────────────────┐
│                    DEAD LETTER QUEUE                         │
├─────────────────────────────────────────────────────────────┤
│  Trigger: Max retries exceeded (default: 10)               │
│  Storage: Separate Kafka topic (clovis.dlq)                 │
│  Schema: { originalEvent, error, failedAt, retryCount }     │
│  Alerting: PagerDuty on DLQ growth rate > threshold         │
│  Replay: Manual via admin API after root cause fix          │
└─────────────────────────────────────────────────────────────┘
```

**DLQ Properties:**
- **Isolation**: Poison pills never block valid event processing
- **Observability**: Metrics on DLQ size, growth rate, error types
- **Replayability**: Original event preserved for reprocessing
- **Automation**: Auto-replay after fix (with approval)

## Theoretical Foundation: CAP Theorem Applied

| Operation | Consistency | Availability | Partition Tolerance |
|-----------|-------------|--------------|---------------------|
| Checkout | Strong (ACID) | High (no 2PC) | Yes (async relay) |
| Outbox Relay | Eventual | High | Yes |
| Settlement | Eventual | High | Yes |
| Query Reads | Eventual (sub-sec) | High | Yes |

**Key Insight:** Financial systems need strong consistency for money movement (checkout), but can tolerate eventual consistency for analytics (stream processing). The outbox pattern bridges this gap with **RPO=0** (zero data loss) while maintaining availability.

## What's Next

[Part 5: Five-Layer Zero-Docker Testing Pyramid](series-2-fintech-architecture/05-testing-pyramid.md) — Unit, integration, contract, benchmark, and chaos testing layers.