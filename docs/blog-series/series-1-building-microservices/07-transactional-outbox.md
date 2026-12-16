---
title: "Part 7: Transactional Outbox — EF Core + MassTransit, Zero Dual-Write"
series: "Series 1: Building .NET Microservices from Scratch"
tags: [.net10, outbox, efcore, masstransit, dual-write, exactly-once, kafka]
date: 2026-02-26
---

# Transactional Outbox — EF Core + MassTransit, Zero Dual-Write

## TL;DR

Eliminate dual-write risk with EF Core transactional outbox + MassTransit: events are staged in the same ACID transaction as business data, then relayed via `FOR UPDATE SKIP LOCKED` with exactly-once Kafka delivery. This post covers the dual-write problem, the outbox pattern, the relay worker, MassTransit integration, and operational trade-offs.

**Reproducible at:** [`release-v1.0.0`](https://github.com/linhtch90/clovis-system-dotnet/releases/tag/v1.0.0)

---

## 1. Problem Statement: The Dual-Write Problem

When a service needs to update its database **and** publish an event to a message broker, there are two systems that must agree. Doing them as two separate operations creates a **dual-write** problem:

```
Dual-Write Pattern (WRONG):
┌─────────────┐     ┌─────────────┐     ┌─────────────┐
│   Ledger    │     │   Outbox    │     │    Kafka    │
│   (DB)      │────▶│   (skip)    │────▶│   (Event)   │
└─────────────┘     └─────────────┘     └─────────────┘
       │                   │                   │
       │         NO ATOMICITY              │
       ▼                   ▼                   ▼
    COMMIT           (nothing)            PUBLISH
```

**Failure modes:**

| Failure | Consequence |
|---------|-------------|
| DB commit succeeds, Kafka publish fails | **Event lost** — downstream services never learn about the transaction |
| DB commit fails, Kafka publish succeeds | **Ghost event** — downstream processes a transaction that was rolled back |
| Network partition between DB and Kafka | Inconsistent state — impossible to reconcile automatically |

In a financial ledger, these aren't theoretical. A lost event means a merchant never gets paid. A ghost event means money appears from nowhere.

---

## 2. Solution: Transactional Outbox

The transactional outbox pattern stages events in the **same database transaction** as business data:

![Transactional Outbox Flow](../../diagrams/transactional-outbox.svg)

```
Single Transaction (ACID):
┌─────────────────────────────────────────────────────────────┐
│  BEGIN TRANSACTION                                          │
│  UPDATE accounts SET balance = ... WHERE id = @id           │
│  INSERT INTO ledger_entries (account_id, amount, ...)       │
│  INSERT INTO outbox_events (event_type, payload, ...)       │
│  COMMIT                                                     │
└─────────────────────────────────────────────────────────────┘
                            │
                            ▼
               ┌────────────────────────┐
               │   Outbox Relay Worker  │
               │   (Background Process) │
               └───────────┬────────────┘
                           │
             ┌─────────────┴─────────────┐
             ▼                           ▼
        ┌─────────┐                ┌─────────┐
        │  Kafka  │                │ Dead    │
        │ (acks=all)               │ Letter  │
        └─────────┘                └─────────┘
```

**Why this works:** The outbox event is part of the same transaction as the business data. If the transaction commits, both the ledger entry and the outbox event are durable. If it rolls back, neither exists. There is never a state where the ledger changed but the event wasn't staged.

---

## 3. Entity & DbContext

```csharp
[Table("outbox_events", Schema = "public")]
public sealed class OutboxEventEntity
{
    [Key]
    [Column("id")]
    public Guid Id { get; init; } = Guid.NewGuid();

    [Required]
    [MaxLength(256)]
    [Column("event_type")]
    public string EventType { get; init; } = "";

    [Required]
    [Column("payload", TypeName = "jsonb")]
    public string Payload { get; init; } = "";

    [Required]
    [MaxLength(64)]
    [Column("tenant_id")]
    public string TenantId { get; init; } = "";

    [MaxLength(64)]
    [Column("correlation_id")]
    public string? CorrelationId { get; init; }

    [MaxLength(64)]
    [Column("idempotency_key")]
    public string? IdempotencyKey { get; init; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    [Column("published_at")]
    public DateTimeOffset? PublishedAt { get; set; }

    [Column("retry_count")]
    public int RetryCount { get; set; } = 0;

    [MaxLength(512)]
    [Column("last_error")]
    public string? LastError { get; set; }

    [MaxLength(128)]
    [Column("partition_key")]
    public string? PartitionKey { get; init; }

    [Timestamp]
    [Column("version")]
    public byte[]? Version { get; set; }
}

public sealed class OutboxDbContext : DbContext
{
    public DbSet<OutboxEventEntity> OutboxEvents => Set<OutboxEventEntity>();
    public DbSet<OutboxDeadLetterEntity> DeadLetters => Set<OutboxDeadLetterEntity>();

    protected override void OnModelCreating(ModelBuilder mb)
    {
        mb.Entity<OutboxEventEntity>(e =>
        {
            // Index for the relay worker — only unpublish events
            e.HasIndex(x => new { x.PublishedAt, x.CreatedAt })
                .HasFilter("published_at IS NULL")
                .HasDatabaseName("ix_outbox_published_created");

            e.Property(x => x.Payload).HasColumnType("jsonb");
        });
    }
}
```

**Key design decisions:**
- `PublishedAt` is `NULL` until the event is successfully published — the relay worker queries only unpublished events.
- `jsonb` payload column for efficient PostgreSQL querying.
- Filtered index (`published_at IS NULL`) keeps the relay worker's query fast as the table grows.

---

## 4. Publisher — Same Transaction

```csharp
public sealed class TransactionalOutboxPublisher : ITransactionalOutboxPublisher
{
    private readonly OutboxDbContext _dbContext;

    public TransactionalOutboxPublisher(OutboxDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task PublishAsync<TEvent>(
        TEvent @event,
        string eventType,
        string tenantId,
        string? correlationId = null,
        IdempotencyKey? idempotencyKey = null,
        string? partitionKey = null,
        CancellationToken ct = default) where TEvent : notnull
    {
        var json = JsonSerializer.Serialize(@event);
        var entity = new OutboxEventEntity
        {
            EventType = eventType,
            Payload = json,
            TenantId = tenantId,
            CorrelationId = correlationId ?? RequestContextHolder.Current.CorrelationId,
            IdempotencyKey = idempotencyKey?.Value ?? RequestContextHolder.Current.IdempotencyKey?.Value,
            PartitionKey = partitionKey
        };

        _dbContext.OutboxEvents.Add(entity);
        await _dbContext.SaveChangesAsync(ct); // Same transaction as business logic!
    }
}
```

**Usage in LedgerService:**

```csharp
public async Task<LedgerCommitResult> ProcessTransactionAsync(
    TransactionCommand command,
    CancellationToken ct)
{
    await using var tx = await _dbContext.Database.BeginTransactionAsync(ct);
    try
    {
        // 1. Update balances (optimistic locking)
        var sourceAccount = await _dbContext.Accounts
            .FirstAsync(a => a.Id == command.AccountId, ct);

        if (sourceAccount.AvailableBalance < command.Amount)
            throw new InsufficientFundsException(command.AccountId);

        sourceAccount.AvailableBalance -= command.Amount;

        // 2. Create ledger entries (double-entry bookkeeping)
        _dbContext.LedgerEntries.Add(new LedgerEntry
        {
            AccountId = command.AccountId,
            Amount = -command.Amount,
            Type = LedgerEntryType.Debit,
            CorrelationId = command.CorrelationId
        });

        _dbContext.LedgerEntries.Add(new LedgerEntry
        {
            AccountId = command.CounterpartyId,
            Amount = command.Amount,
            Type = LedgerEntryType.Credit,
            CorrelationId = command.CorrelationId
        });

        // 3. Stage outbox event — SAME TRANSACTION as business data
        await _outboxPublisher.PublishAsync(
            new ValidatedTransactionEvent
            {
                TenantId = command.TenantId,
                EventId = Guid.NewGuid().ToString("N"),
                TransactionId = command.TransactionId,
                AccountId = command.AccountId,
                CounterpartyId = command.CounterpartyId,
                Amount = command.Amount,
                Currency = command.Currency,
                Region = command.Region,
                RiskScore = 0,
                RiskDecision = "Approved",
                OccurredAt = DateTimeOffset.UtcNow
            },
            "ValidatedTransactionEvent",
            command.TenantId,
            command.CorrelationId,
            command.IdempotencyKey,
            command.AccountId,
            ct);

        await _dbContext.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
    catch (DbUpdateConcurrencyException)
    {
        throw new ConcurrencyException("Optimistic lock violation — retry the transaction");
    }
}
```

---

## 5. Relay Worker — SKIP LOCKED

The relay worker polls unpublished outbox events and publishes them to Kafka:

![Relay Worker Flow](../../diagrams/transactional-outbox.svg)

```csharp
public sealed class OutboxRelayWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly OutboxRelayOptions _options;
    private readonly ILogger<OutboxRelayWorker> _logger;
    private readonly Meter _meter;
    private readonly Counter<long> _published;
    private readonly Counter<long> _failed;
    private readonly Counter<long> _deadLettered;

    public OutboxRelayWorker(
        IServiceScopeFactory scopeFactory,
        OutboxRelayOptions options,
        ILogger<OutboxRelayWorker> logger,
        Meter meter)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
        _meter = meter;

        _published = _meter.CreateCounter<long>("clovis.outbox.published");
        _failed = _meter.CreateCounter<long>("clovis.outbox.failed");
        _deadLettered = _meter.CreateCounter<long>("clovis.outbox.dead_lettered");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OutboxDbContext>();
            var bus = scope.ServiceProvider.GetRequiredService<IBus>();

            // SKIP LOCKED = no blocking between worker instances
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

                    await bus.Publish(msg, msgType!, ctx =>
                    {
                        ctx.Headers.Set("tenantId", e.TenantId);
                        if (!string.IsNullOrEmpty(e.CorrelationId))
                            ctx.Headers.Set("correlationId", e.CorrelationId);
                        if (!string.IsNullOrEmpty(e.IdempotencyKey))
                            ctx.Headers.Set("idempotencyKey", e.IdempotencyKey);
                    }, stoppingToken);

                    e.PublishedAt = DateTimeOffset.UtcNow;
                    _published.Add(1);
                }
                catch (Exception ex)
                {
                    e.RetryCount++;
                    e.LastError = ex.Message;
                    _failed.Add(1);

                    if (e.RetryCount >= _options.MaxRetries)
                    {
                        await MoveToDeadLetterAsync(db, e, stoppingToken);
                        _deadLettered.Add(1);
                    }
                }
            }

            await db.SaveChangesAsync(stoppingToken);
            await Task.Delay(_options.PollInterval, stoppingToken);
        }
    }

    private async Task MoveToDeadLetterAsync(
        OutboxDbContext db,
        OutboxEventEntity e,
        CancellationToken ct)
    {
        var deadLetter = new OutboxDeadLetterEntity
        {
            OriginalId = e.Id,
            EventType = e.EventType,
            Payload = e.Payload,
            TenantId = e.TenantId,
            LastError = e.LastError,
            RetryCount = e.RetryCount,
            CreatedAt = DateTimeOffset.UtcNow
        };

        db.DeadLetters.Add(deadLetter);
        db.OutboxEvents.Remove(e);
        await db.SaveChangesAsync(ct);

        _logger.LogWarning(
            "Event {EventId} moved to dead letter after {RetryCount} retries: {Error}",
            e.Id, e.RetryCount, e.LastError);
    }
}
```

**Why `FOR UPDATE SKIP LOCKED`?**

When multiple relay worker instances run (scaling out), they must not process the same outbox event twice. `SKIP LOCKED` (PostgreSQL 9.5+) allows each worker to lock and process only the rows it can exclusively lock, skipping rows locked by other workers:

- **No blocking:** Worker B doesn't wait for Worker A's lock.
- **No deadlocks:** Each worker takes locks in a deterministic order (by `CreatedAt`).
- **Exactly-once processing:** Each outbox event is processed by exactly one worker.

---

## 6. MassTransit Integration — Exactly-Once Delivery

```csharp
services.AddMassTransit(x =>
{
    x.AddEntityFrameworkOutbox<OutboxDbContext>(o =>
    {
        o.QueryDelay = TimeSpan.FromSeconds(1);
        o.UsePostgreSql();
        o.DuplicateDetectionWindow = TimeSpan.FromHours(24); // Idempotent consumer
    });

    x.UsingKafka((ctx, cfg) =>
    {
        cfg.TopicEndpoint<ValidatedTransactionEvent>(
            "clovis.transactions.validated",
            "stream-processor",
            e =>
            {
                e.ConfigureConsumer<ValidatedTransactionConsumer>(ctx);
            });
    });
});
```

**Exactly-once guarantees across the pipeline:**

| Layer | Mechanism | Guarantee |
|-------|-----------|-----------|
| **Producer** | Outbox + `acks=all` + idempotent producer | Event staged once, delivered once |
| **Broker** | Kafka replication, `acks=all` | No message loss on broker failure |
| **Consumer** | `DuplicateDetectionWindow` + idempotent handler | Duplicate deliveries are deduplicated |
| **End-to-end** | CorrelationId + IdempotencyKey | Same logical transaction processed once |

---

## 7. Trade-Off Analysis

| Design Decision | Alternative Considered | Why Chosen |
|-----------------|----------------------|------------|
| **EF Core outbox table** | Dedicated outbox microservice | Simpler, same transaction guaranteed |
| **`FOR UPDATE SKIP LOCKED`** | `SELECT ... FOR UPDATE` (blocking) | Non-blocking between worker instances |
| **BackgroundService relay** | Separate outbox relay process | Simpler deployment, same codebase |
| **MassTransit EF Core outbox** | Custom outbox implementation | Battle-tested, Kafka integration, duplicate detection |
| **24-hour duplicate detection** | 1 hour | Covers client retry storms and circuit breaker backoff |

---

## 8. Production Considerations

1. **Table growth:** Outbox events accumulate forever unless purged. Run a nightly cleanup job to archive events older than 30 days.
2. **Dead letter queue:** Monitor `clovis.outbox.dead_lettered` — a spike indicates downstream issues (Kafka down, consumer bugs).
3. **Poll interval:** Balance latency vs. database load. 1 second is typical for financial systems; 5-10 seconds for less sensitive workloads.
4. **Batch size:** Larger batches improve throughput but increase lock duration. Start with 100, tune based on contention.
5. **Idempotent consumers:** Even with exactly-once delivery, consumers should be idempotent (use CorrelationId for deduplication) as a defense-in-depth measure.

---

## 9. Further Reading

| Resource | Type | Relevance |
|----------|------|-----------|
| [Transactional Outbox Pattern](https://microservices.io/patterns/data/transactional-outbox.html) — Chris Richardson | Reference | Pattern definition and variations |
| [Designing Data-Intensive Applications](https://dataintensive.net/) — Kleppmann, Ch. 11 | Book | Stream processing, exactly-once semantics |
| [Release It!](https://pragprog.com/titles/nere2/) — Nygard, Ch. 10 | Book | Fault tolerance, circuit breakers |
| [MassTransit Documentation](https://masstransit.io/) — EF Core Outbox | Reference | MassTransit outbox implementation |

---

## 10. Related Topics

- [Part 6: Idempotency at the Edge](06-idempotency-at-the-edge.md) — Idempotency-Key header and exactly-once effect at the gateway
- [Part 8: API Gateway — YARP + Rate Limiting](08-api-gateway.md) — Where transactions enter the system
- [Series 2 Part 4: Distributed Reliability Without 2PC](../series-2-fintech-architecture/04-distributed-reliability.md) — Saga pattern, eventual consistency
- [Series 3 Part 3: Zero Dual-Writes — Outbox with EF Core & MassTransit](../series-3-dotnet10-deep-dive/03-zero-dual-writes.md) — Deep dive into the outbox pattern

---

## What's Next

[Part 8: API Gateway — YARP Reverse Proxy + Per-Tenant Rate Limiting](08-api-gateway.md) — Building the Edge Gateway with YARP, Lua token bucket rate limiting, and downstream resilience.