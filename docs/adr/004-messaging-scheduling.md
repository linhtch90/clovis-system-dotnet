# ADR 004: MassTransit for Messaging, Hangfire for Scheduling

**Status**: Accepted
**Date**: 2026-12-16

## Context
Two distinct background processing needs: message-driven (Kafka, outbox, sagas) vs time-driven (cron, retries, dashboard).

## Decision
| Responsibility | Technology |
|----------------|------------|
| Transactional Outbox Relay | MassTransit EF Core Outbox |
| Kafka Consumer (StreamProcessor) | MassTransit Kafka |
| Inter-service Commands/Events | MassTransit |
| Saga Orchestration (EOD) | MassTransit State Machine |
| Recurring Cron Jobs | Hangfire |
| Dashboard/Retries | Hangfire Dashboard |

## Consequences
- ✅ Clear separation of concerns
- ✅ MassTransit: exactly-once, saga, Kafka native
- ✅ Hangfire: cron, dashboard, retries
- ⚠️ Two libraries to maintain

## References
- [MassTransit Documentation](https://masstransit.io/)
- [Hangfire Documentation](https://www.hangfire.io/)