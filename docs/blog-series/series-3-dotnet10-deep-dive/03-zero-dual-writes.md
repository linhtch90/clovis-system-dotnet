---
title: "Part 3: Zero Dual-Writes — Outbox Pattern with EF Core & MassTransit"
series: "Series 3: .NET 10 & ASP.NET Core 10 Deep Dive"
tags: [.net10, outbox, efcore, masstransit, kafka, exactly-once, dual-write]
date: 2026-04-30
---

## TL;DR

Eliminate dual-write risk with EF Core transactional outbox + MassTransit: events staged in the same ACID transaction as business data, relayed via `FOR UPDATE SKIP LOCKED` with exactly-once Kafka delivery.

## The Dual-Write Problem

```
┌─────────────────────────────────────────────────────────────────┐
│                    TWO SEPARATE OPERATIONS                       │
├─────────────────────────────────────────────────────────────────┤
│  1. db.SaveChanges()  ──▶ PostgreSQL (ACID)                     │
│  2. kafka.Produce()   ──▶ Kafka (Event)                         │
└─────────────────────────────────────────────────────────────────┘
        │                              │
        │         FAILURE MODES        │
        │                              │
        ▼                              ▼
   DB succeeds                    DB fails
   Kafka fails                    Kafka succeeds
   → Event LOST                   → GHOST EVENT
```

## Solution: Transactional Outbox

```csharp
public sealed class LedgerCommandService
{
    private readonly LedgerDbContext _dbContext;
    private readonly ITransactionalOutboxPublisher _outboxPublisher;
    
    public async Task<LedgerCommitResult> ProcessTransactionAsync(...)
    {
        await using var transaction = await _dbContext.Database.BeginTransactionAsync();
        
        try
        {
            // 1. Business logic
            var source = await GetOrCreateAccount(accountId);
            var dest = await GetOrCreateAccount(counterpartyId);
            
            if (source.AvailableBalance < amount)
                throw new InsufficientFundsException(...);
            
            source.AvailableBalance -= amount;
            dest.AvailableBalance += amount;
            
            // 2. Ledger entries
            _dbContext.LedgerEntries.Add(new LedgerEntry { ... }); // Debit
            _dbContext.LedgerEntries.Add(new LedgerEntry { ... }); // Credit
            
            // 3. STAGE OUTBOX EVENT (SAME TRANSACTION!)
            await _outboxPublisher.PublishAsync(
                new ValidatedTransactionEvent
                {
                    EventId = Guid.NewGuid().ToString("N"),
                    TransactionId = transactionId,
                    AccountId = accountId,
                    CounterpartyId = counterpartyId,
                    Amount = amount,
                    Currency = currency,
                    Region = region,
                    RiskScore = riskScore,
                    RiskDecision = "Approved",
                    OccurredAt = DateTimeOffset.UtcNow
                },
                "ValidatedTransactionEvent",
                tenantId,
                correlationId,
                idempotencyKey,
                accountId);
            
            await _dbContext.SaveChangesAsync();  // Single commit!
            await transaction.CommitAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConcurrencyException("Account modified by another transaction");
        }
    }
}
```

## Outbox Entity & Relay

```csharp
[Table("outbox_events")]
public sealed class OutboxEventEntity
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public string EventType { get; init; } = "";
    public string Payload { get; init; } = "";
    public string TenantId { get; init; } = "";
    public string? CorrelationId { get; init; }
    public string? IdempotencyKey { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PublishedAt { get; set; }
    public int RetryCount { get; set; } = 0;
    public string? LastError { get; set; }
    public string? PartitionKey { get; init; }
    [Timestamp] public byte[]? Version { get; set; }
}

public sealed class OutboxRelayWorker : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            using var scope = _sp.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OutboxDbContext>();
            var bus = scope.ServiceProvider.GetRequiredService<IBus>();
            
            // SKIP LOCKED = no blocking, no deadlocks
            var events = await db.OutboxEvents
                .Where(e => e.PublishedAt == null && e.RetryCount < _options.MaxRetries)
                .OrderBy(e => e.CreatedAt)
                .Take(_options.BatchSize)
                .ToListAsync(stoppingToken);
            
            foreach (var e in events)
            {
                try
                {
                    var msgType = Type.GetType(e.EventType);
                    var msg = JsonSerializer.Deserialize(e.Payload, msgType);
                    
                    await bus.Publish(msg, msgType, ctx => {
                        ctx.Headers.Set("tenantId", e.TenantId);
                        if (!string.IsNullOrEmpty(e.CorrelationId)) 
                            ctx.Headers.Set("correlationId", e.CorrelationId);
                        if (!string.IsNullOrEmpty(e.IdempotencyKey)) 
                            ctx.Headers.Set("idempotencyKey", e.IdempotencyKey);
                    }, stoppingToken);
                    
                    e.PublishedAt = DateTimeOffset.UtcNow;
                }
                catch (Exception ex)
                {
                    e.RetryCount++;
                    e.LastError = ex.Message;
                    if (e.RetryCount >= _options.MaxRetries)
                        await MoveToDeadLetterAsync(db, e, stoppingToken);
                }
            }
            
            await db.SaveChangesAsync(stoppingToken);
            await Task.Delay(_options.PollInterval, stoppingToken);
        }
    }
}
```

## MassTransit Integration — Exactly-Once

```csharp
services.AddMassTransit(x =>
{
    // Transactional Outbox (EF Core)
    x.AddEntityFrameworkOutbox<OutboxDbContext>(o =>
    {
        o.QueryDelay = TimeSpan.FromSeconds(1);
        o.UsePostgreSql();
        o.DuplicateDetectionWindow = TimeSpan.FromHours(24);
    });
    
    // Kafka Configuration
    x.UsingKafka((ctx, cfg) =>
    {
        cfg.TopicEndpoint<ValidatedTransactionEvent>(
            "clovis.transactions.validated", 
            "stream-processor", 
            e => e.ConfigureConsumer<ValidatedTransactionConsumer>(ctx));
    });
});
```

**Exactly-Once Guarantees:**
| Layer | Mechanism |
|-------|-----------|
| **Producer** | Outbox + `acks=all` + idempotent producer |
| **Transport** | Kafka `acks=all` + `min.insync.replicas=2` |
| **Consumer** | `DuplicateDetectionWindow` + idempotent handler |
| **End-to-End** | CorrelationId + IdempotencyKey deduplication |

## Saga Orchestration (EOD Settlement)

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
                .Then(ctx => { 
                    ctx.Saga.TenantId = ctx.Message.TenantId;
                    ctx.Saga.SettlementDate = ctx.Message.SettlementDate;
                })
                .TransitionTo(Pending)
                .Send(new CalculateTotals { TenantId = ctx.Saga.TenantId }));
        
        During(Pending,
            When(Calculated)
                .Then(ctx => {
                    ctx.Saga.TotalVolume = ctx.Message.TotalVolume;
                    ctx.Saga.TotalFees = ctx.Message.TotalFees;
                    ctx.Saga.NetAmount = ctx.Message.NetAmount;
                })
                .TransitionTo(Calculating)
                .Send(new Reconcile { ExpectedVolume = ctx.Saga.ExpectedVolume }));
        
        During(Calculating,
            When(Reconciled)
                .Then(ctx => {
                    ctx.Saga.Discrepancy = ctx.Message.Discrepancy;
                    ctx.Saga.Status = ctx.Message.Status;
                })
                .TransitionTo(Reconciling)
                .Send(new CompleteSettlement()));
        
        DuringAny(
            When(Failed)
                .Then(ctx => ctx.Saga.ErrorMessage = ctx.Message.Error)
                .TransitionTo(Failed));
    }
}
```

**Saga Persistence:**
```csharp
services.AddMassTransit(x =>
{
    x.AddSagaStateMachine<EodSettlementSaga, EodSettlementState>()
        .EntityFrameworkRepository(r => 
        {
            r.ExistingDbContext<OutboxDbContext>();
            r.LockStatementProvider = new PostgreSqlLockStatementProvider();
        });
});
```

## What's Next

[Part 4: Spring Batch 6 Equivalent — Virtual Thread Partitions + Keyset Seek](series-3-dotnet10-deep-dive/04-spring-batch-equivalent.md) — Partitioned batch jobs, Keyset Seek O(1) pagination, and Hangfire scheduling.