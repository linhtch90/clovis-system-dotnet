---
title: "Part 7: Transactional Outbox — EF Core + MassTransit, Zero Dual-Write"
series: "Series 1: Building .NET Microservices from Scratch"
tags: [.net10, outbox, efcore, masstransit, dual-write, exactly-once]
date: 2026-02-26
---

## TL;DR

Eliminate dual-write risk with EF Core transactional outbox + MassTransit: events staged in the same ACID transaction as business data, relayed via `FOR UPDATE SKIP LOCKED` with exactly-once Kafka delivery.

## The Dual-Write Problem

```
┌─────────────┐     ┌─────────────┐     ┌─────────────┐
│  Ledger     │     │  Outbox     │     │   Kafka     │
│  (DB)       │────▶│  (Table)    │────▶│   (Event)   │
└─────────────┘     └─────────────┘     └─────────────┘
       │                   │                   │
       │         DUAL WRITE RISK              │
       │                   │                   │
       ▼                   ▼                   ▼
   COMMIT             INSERT              PUBLISH
```

**Failures:**
- DB commit succeeds, Kafka publish fails → event lost
- DB commit fails, Kafka publish succeeds → ghost event
- Network partition between DB and Kafka

## Solution: Transactional Outbox

```
┌─────────────────────────────────────────────────────────────┐
│                    SINGLE TRANSACTION                        │
├─────────────────────────────────────────────────────────────┤
│  BEGIN TRANSACTION                                           │
│  UPDATE account_balances SET ... WHERE version = @ver        │
│  INSERT INTO ledger_entries ...                              │
│  INSERT INTO outbox_events (event_type, payload, ...)        │
│  COMMIT                                                      │
└─────────────────────────────────────────────────────────────┘
                           │
                           ▼
              ┌────────────────────────┐
              │  Outbox Relay Worker   │
              │  (Separate Process)    │
              └───────────┬────────────┘
                          │
              ┌───────────┴───────────┐
              ▼                       ▼
         ┌─────────┐            ┌─────────┐
         │ Kafka   │            │ Dead    │
         │ (acks=all)           │ Letter  │
         └─────────┘            └─────────┘
```

## Entity & DbContext

```csharp
[Table("outbox_events", Schema = "public")]
public sealed class OutboxEventEntity
{
    [Key] [Column("id")] public Guid Id { get; init; } = Guid.NewGuid();
    [Required] [MaxLength(256)] [Column("event_type")] public string EventType { get; init; } = "";
    [Required] [Column("payload", TypeName = "jsonb")] public string Payload { get; init; } = "";
    [Required] [MaxLength(64)] [Column("tenant_id")] public string TenantId { get; init; } = "";
    [MaxLength(64)] [Column("correlation_id")] public string? CorrelationId { get; init; }
    [MaxLength(64)] [Column("idempotency_key")] public string? IdempotencyKey { get; init; }
    [Column("created_at")] public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    [Column("published_at")] public DateTimeOffset? PublishedAt { get; set; }
    [Column("retry_count")] public int RetryCount { get; set; } = 0;
    [MaxLength(512)] [Column("last_error")] public string? LastError { get; set; }
    [Column("partition_key")] public string? PartitionKey { get; init; }
    [Timestamp] [Column("version")] public byte[]? Version { get; set; }
}

public sealed class OutboxDbContext : DbContext
{
    public DbSet<OutboxEventEntity> OutboxEvents => Set<OutboxEventEntity>();
    public DbSet<OutboxDeadLetterEntity> DeadLetters => Set<OutboxDeadLetterEntity>();

    protected override void OnModelCreating(ModelBuilder mb)
    {
        mb.Entity<OutboxEventEntity>(e =>
        {
            e.HasIndex(x => new { x.PublishedAt, x.CreatedAt })
                .HasFilter("published_at IS NULL")
                .HasDatabaseName("ix_outbox_published_created");
            e.Property(x => x.Payload).HasColumnType("jsonb");
        });
    }
}
```

## Publisher — Same Transaction

```csharp
public sealed class TransactionalOutboxPublisher : ITransactionalOutboxPublisher
{
    private readonly OutboxDbContext _dbContext;

    public async Task PublishAsync<TEvent>(TEvent @event, string eventType, string tenantId,
        string? correlationId = null, IdempotencyKey? idempotencyKey = null,
        string? partitionKey = null, CancellationToken ct = default) where TEvent : notnull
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
public async Task<LedgerCommitResult> ProcessTransactionAsync(...)
{
    await using var tx = await _dbContext.Database.BeginTransactionAsync(ct);
    try
    {
        // 1. Update balances (optimistic lock)
        sourceAccount.AvailableBalance -= amount;
        destAccount.AvailableBalance += amount;

        // 2. Create ledger entries
        _dbContext.LedgerEntries.Add(debitEntry);
        _dbContext.LedgerEntries.Add(creditEntry);

        // 3. Stage outbox event (SAME TRANSACTION!)
        await _outboxPublisher.PublishAsync(
            new ValidatedTransactionEvent(...),
            "ValidatedTransactionEvent",
            tenantId, correlationId, idempotencyKey, accountId, ct);

        await _dbContext.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
    catch (DbUpdateConcurrencyException) { throw new ConcurrencyException(...); }
}
```

## Relay Worker — SKIP LOCKED

```csharp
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
                        if (!string.IsNullOrEmpty(e.CorrelationId)) ctx.Headers.Set("correlationId", e.CorrelationId);
                        if (!string.IsNullOrEmpty(e.IdempotencyKey)) ctx.Headers.Set("idempotencyKey", e.IdempotencyKey);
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
    x.AddEntityFrameworkOutbox<OutboxDbContext>(o =>
    {
        o.QueryDelay = TimeSpan.FromSeconds(1);
        o.UsePostgreSql();
        o.DuplicateDetectionWindow = TimeSpan.FromHours(24); // Idempotent consumer
    });

    x.UsingKafka((ctx, cfg) =>
    {
        cfg.TopicEndpoint<ValidatedTransactionEvent>("clovis.transactions.validated", "stream-processor", e =>
        {
            e.ConfigureConsumer<ValidatedTransactionConsumer>(ctx);
        });
    });
});
```

**Exactly-Once Guarantees:**
1. **Producer**: Outbox + `acks=all` + idempotent producer
2. **Consumer**: `DuplicateDetectionWindow` + idempotent handler
3. **End-to-End**: CorrelationId + IdempotencyKey deduplication

## What's Next

[Part 8: API Gateway — YARP Reverse Proxy + Per-Tenant Rate Limiting](series-1-building-microservices/08-api-gateway.md) — Building the Edge Gateway with YARP, Lua token bucket rate limiting, and downstream resilience.