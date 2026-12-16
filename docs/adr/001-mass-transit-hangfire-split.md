# ADR 001: MassTransit and Hangfire Responsibility Split

**Status**: Accepted
**Date**: 2026-12-16
**Deciders**: Architecture Team

## Context

The Clovis System (.NET 10 port of Project Ariel) requires two distinct background processing capabilities:

1. **High-throughput event processing**: Kafka consumer for StreamProcessor, transactional outbox relay, inter-service messaging, saga orchestration
2. **Scheduled/recurring jobs**: Deterministic EOD settlement at 00:15 UTC, delayed retries, operational dashboard

Both MassTransit and Hangfire provide background processing but with different strengths.

## Decision

| Responsibility | Technology | Rationale |
|----------------|------------|-----------|
| **Transactional Outbox Relay** | MassTransit (EF Core Outbox) | Built-in exactly-once, integrates with EF Core transactions, no dual-write |
| **Kafka Consumer (StreamProcessor)** | MassTransit Kafka | Partitioned consumers, exactly-once semantics, consumer group management |
| **Inter-service Commands/Events** | MassTransit | Request/response, publish/subscribe, saga orchestration |
| **Saga Orchestration (EOD Settlement)** | MassTransit State Machine | Durable, replayable, observable, checkpointed |
| **Recurring Scheduled Jobs (Cron)** | Hangfire | Cron expressions, dashboard, retries, delayed jobs |
| **Operational Visibility** | Hangfire Dashboard | Built-in UI for job monitoring |

## Consequences

### Positive
- Clear separation of concerns
- MassTransit handles all message-driven workloads with exactly-once guarantees
- Hangfire provides excellent operational tooling for scheduled work
- No overlap/confusion between the two systems

### Negative
- Two background processing libraries to learn/maintain
- Slightly larger dependency footprint

### Neutral
- Both integrate with ASP.NET Core DI and OpenTelemetry
- Both support PostgreSQL for persistence

## Implementation Notes

### MassTransit Configuration
```csharp
services.AddMassTransit(x =>
{
    x.AddEntityFrameworkOutbox<OutboxDbContext>(o => o.UsePostgreSql());
    x.AddConsumer<ValidatedTransactionConsumer>();
    x.AddSagaStateMachine<EodSettlementSaga, EodSettlementState>()
        .EntityFrameworkRepository(r => r.ExistingDbContext<OutboxDbContext>());
    
    x.UsingKafka((ctx, cfg) =>
    {
        cfg.TopicEndpoint<ValidatedTransactionEvent>("clovis.transactions.validated", "stream-processor", e =>
        {
            e.ConfigureConsumer<ValidatedTransactionConsumer>(ctx);
        });
    });
});
```

### Hangfire Configuration
```csharp
services.AddHangfire(config =>
    config.UsePostgreSqlStorage(connectionString));

services.AddHangfireServer(options =>
{
    options.WorkerCount = Environment.ProcessorCount;
});

RecurringJob.AddOrUpdate<IEodSettlementJob>(
    "eod-settlement",
    job => job.ExecuteAsync(CancellationToken.None),
    "0 15 * * *"); // 00:15 UTC
```

## Alternatives Considered

1. **Hangfire only**: Lacks native Kafka consumer, saga orchestration, transactional outbox
2. **MassTransit only**: No built-in cron scheduling or dashboard (quartz integration is complex)
3. **Quartz.NET + MassTransit**: More complex than Hangfire for simple cron jobs
4. **Custom BackgroundService**: Reinventing scheduling, retries, dashboard

## References

- [MassTransit Documentation](https://masstransit.io/)
- [Hangfire Documentation](https://www.hangfire.io/)
- [Project Ariel Architecture Deep-Dive](../architecture/architecture-deep-dive.md)