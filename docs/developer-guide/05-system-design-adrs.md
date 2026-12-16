# 05 — System Design & ADRs

## Service Dependency Graph

Understand how all services, data stores, and queues interact:

![Service Dependency Graph](../../diagrams/service-dependency-graph.svg)

## Architectural Decision Records (ADRs)

All significant decisions are documented as ADRs in `docs/adr/`:

| ADR | Title | Status | Key Decision |
|-----|-------|--------|--------------|
| [001](docs/adr/001-mass-transit-hangfire-split.md) | MassTransit/Hangfire Split | Accepted | MassTransit for event-driven, Hangfire for cron |
| [002](docs/adr/002-ef-core-orm.md) | EF Core 10 as Primary ORM | Accepted | Compiled models, hot-path `ExecuteUpdateAsync` |
| [003](docs/adr/003-classic-controllers.md) | Classic Controllers | Accepted | Explicit routing, OpenAPI, Spring MVC parity |
| [004](docs/adr/004-messaging-scheduling.md) | Messaging & Scheduling | Accepted | MassTransit + Hangfire separation |
| [005](docs/adr/005-two-tier-cache.md) | Two-Tier Near-Cache | Accepted | MemoryCache + Redis + Pub/Sub invalidation |

## System Design Principles

### 1. Bounded Contexts

Each service owns its data and exposes contracts:

| Service | Boundary | Key Responsibilities |
|---------|----------|---------------------|
| **Edge Gateway** | Edge concerns | Rate limit, auth, YARP routing |
| **Ingestion** | Orchestration, idempotency | Idempotency barrier, fans out to Risk & Ledger |
| **Risk** | Pure evaluation logic | Parallel risk checks with deadline |
| **Ledger** | System of record (ACID) | Double-entry bookkeeping, optimistic locking |
| **Stream** | Event processing, polyglot sinks | Kafka consumer, ClickHouse/ScyllaDB/Redis sinks |
| **Query** | Read models (CQRS) | OLAP queries, telemetry, near-cache |
| **Batch** | Partitioned, scheduled work | EOD settlement, partition processing |

### 2. Data Consistency Model

| Operation | Consistency | Mechanism |
|-----------|-------------|-----------|
| Checkout | Strong (ACID) | PostgreSQL transaction + optimistic lock |
| Idempotency | Strong | Redis Lua `SET NX PX` |
| Outbox Relay | Eventual (RPO=0) | `FOR UPDATE SKIP LOCKED` + Kafka `acks=all` |
| Stream Sinks | Eventual | Micro-batch, at-least-once |
| Query Reads | Eventual (sub-sec) | Near-Cache with Pub/Sub invalidation |
| Batch | Eventual | Partitioned, checkpointed |

### 3. Failure Modes & Mitigations

| Failure | Detection | Mitigation |
|---------|-----------|------------|
| RiskEngine down | Circuit breaker open | Fallback to `ManualReviewRequired` |
| Redis blackout | L1 cache miss spike | L1 serves reads, writes queue |
| Kafka lag > threshold | KEDA/Prometheus alert | Scale StreamProcessor pods |
| DB connection exhaustion | Pool metrics | HikariCP max 100, retry logic |
| Poison pill flood | DLQ growth rate | Auto-quarantine, alerting |

### 4. Capacity Planning (Little's Law & USL)

**Little's Law**: `L = λ × W`
- Target: 20K RPS, 15ms P99 → `Concurrency = 20,000 × 0.015 = 300`
- Provision: 500 concurrent connections (headroom)

**Universal Scalability Law**: `C(N) = N / (1 + σ(N−1) + κN(N−1))`
- `σ` (contention) ≈ 0.1, `κ` (coherency) ≈ 0.01
- Peak throughput at `N* = √((1−σ)/κ) ≈ 9.5` → scale horizontally beyond 10 pods

### 5. Observability Strategy

| Signal | Tool | Retention |
|--------|------|-----------|
| Metrics | Prometheus + Grafana | 30 days |
| Logs | Loki + Grafana | 30 days |
| Traces | Tempo/Jaeger | 7 days |
| Profiles | Pyroscope/continuous | 14 days |

**SLOs:**
- Availability: 99.95% (4.38 min/month downtime)
- Latency P99: < 15ms (checkout), < 500ms (batch)
- Error Rate: < 0.1% (5xx)

---

## Decision Log Template

```markdown
# ADR XXX: Title

**Status**: Proposed | Accepted | Superseded
**Date**: YYYY-MM-DD
**Deciders**: [names]

## Context
[What problem are we solving?]

## Decision
[What did we decide?]

## Consequences

### Positive
- [benefit]

### Negative
- [cost]

### Neutral
- [trade-off]

## Alternatives Considered
1. [Option A] - Rejected because...
2. [Option B] - Rejected because...

## References
- [Link to discussion, benchmark, etc.]
```