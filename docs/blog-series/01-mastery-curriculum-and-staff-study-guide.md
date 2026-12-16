# Master Study Guide & Staff Engineering Syllabus

## 5-Milestone Curriculum

### Milestone 1: Foundations (Weeks 1-4)
**Goal**: Build a production-ready .NET 10 microservice from scratch

| Week | Deliverable | Blog Post | Key Concepts |
|------|-------------|-----------|--------------|
| 1 | Monorepo + Domain + Observability | S1P1-S1P3 | `Directory.Build.props`, records, OTel |
| 2 | Resilience + Caching + Idempotency | S1P4-S1P6 | Polly, TwoTierNearCache, Lua SET NX PX |
| 3 | Outbox + API Gateway | S1P7-S1P8 | MassTransit, YARP, Lua rate limit |
| 4 | **Capstone 1**: End-to-end checkout flow | — | All above integrated |

**Staff Defense Q&A**:
1. Why `AsyncLocal` over `HttpContext` for correlation?
2. How does Lua `SET NX PX` prevent double-charge under network partition?
3. Compare MassTransit outbox vs custom implementation.

---

### Milestone 2: Cloud-Native Architecture (Weeks 5-8)
**Goal**: Design and implement the 7-service platform

| Week | Deliverable | Blog Post | Key Concepts |
|------|-------------|-----------|--------------|
| 5 | Service Boundaries + CQRS | S2P1-S2P3 | Bounded contexts, polyglot persistence |
| 6 | Streaming vs Batch Trade-offs | S2P4 | Kafka, micro-batch, ClickHouse, ScyllaDB |
| 7 | Testing Pyramid + Chaos | S2P5 | BenchmarkDotNet, Simmy, k6 |
| 8 | **Capstone 2**: Deploy to K8s with HPA/KEDA | S2P6 | Docker R2R+PGO, GitOps |

**Staff Defense Q&A**:
1. When to use streaming vs batch for financial data?
2. How does `FOR UPDATE SKIP LOCKED` prevent dual-write?
3. Design a KEDA scaler for Kafka lag with 100x flash sale.

---

### Milestone 3: .NET 10 Mastery (Weeks 9-12)
**Goal**: Deep expertise in .NET 10 performance primitives

| Week | Deliverable | Blog Post | Key Concepts |
|------|-------------|-----------|--------------|
| 9 | Structured Concurrency + Channel<T> | S3P1-S3P3 | `StructuredTaskScope`, `MicroBatchProcessor` |
| 10 | EF Core 10: Compiled Models, Interceptors | S3P4 | AOT-ready, hot-path optimization |
| 11 | MassTransit Saga + Hangfire | S3P5 | State machines, cron, dashboard |
| 12 | **Capstone 3**: Agentic Engineering Workflow | S3P6 | Copilot, arch tests, automated ADRs |

**Staff Defense Q&A**:
1. Compare `StructuredTaskScope` vs `Task.WhenAll` for deadline cancellation.
2. How does `ExecuteUpdateAsync` bypass change tracker?
3. When to use MassTransit saga vs Hangfire job?

---

### Milestone 4: Performance Engineering (Weeks 13-16)
**Goal**: Capacity planning, profiling, production optimization

| Week | Deliverable | Blog Post | Key Concepts |
|------|-------------|-----------|--------------|
| 13 | BenchmarkDotNet + HdrHistogram + ETW/perf | S4P1 | P99, allocations, GC |
| 14 | Little's Law, USL, Queueing Theory | S4P2 | `λ = L/W`, saturation point |
| 15 | .NET GC Tuning + R2R + PGO | S4P3-S4P4 | Server GC, crossgen2, TieredPGO |
| 16 | **Capstone 4**: Production Profiling Lab | S4P5 | Flamegraphs, lock contention, memory leaks |

**Staff Defense Q&A**:
1. Calculate max throughput given P99=15ms and 100 concurrent users (Little's Law).
2. When does USL predict throughput collapse? Show the math.
3. Compare R2R vs full AOT for microservice startup.

---

### Milestone 5: Production Hardening (Weeks 17-20)
**Goal**: Day-2 operations, security, cost, disaster recovery

| Week | Deliverable | Blog Post | Key Concepts |
|------|-------------|-----------|--------------|
| 17 | Schema Evolution + Zero-Downtime Deploy | S5P1 | EF migrations, ClickHouse ALTER |
| 18 | Multi-Tenant Isolation + Security | S5P2 | mTLS, Vault, noisy neighbor |
| 19 | Disaster Recovery + RPO=0 | S5P3 | Outbox replay, settlement re-run |
| 20 | **Capstone 5**: Full Platform Review | S5P4-S5P5 | Cost optimization, cold tier |

**Staff Defense Q&A**:
1. How to rotate encryption keys without downtime?
2. Design a cross-region failover with RPO=0.
3. Calculate cost savings of Iceberg/Parquet vs ClickHouse for 7-year retention.

---

## 12 Staff Interview Defense Questions

| # | Question | Expected Insight |
|---|----------|------------------|
| 1 | **Concurrency**: "Walk me through `StructuredTaskScope` deadline cancellation vs Java's `StructuredTaskScope`." | Understanding of .NET vs Java concurrency models |
| 2 | **Idempotency**: "What happens if Redis fails during `SET NX PX`? How do you guarantee exactly-once?" | Failure modes, fallback strategies |
| 3 | **Outbox**: "Compare transactional outbox vs CDC (Debezium) for event publishing." | Trade-offs, consistency guarantees |
| 4 | **Saga**: "When would you use choreography vs orchestration for EOD settlement?" | Distributed systems patterns |
| 5 | **CQRS**: "How do you handle eventual consistency between ledger and query service?" | Read-model staleness, invalidation |
| 6 | **Batch**: "Why Keyset Seek over OFFSET/LIMIT for 50M rows? Show the query plan difference." | SQL performance, index usage |
| 7 | **Resilience**: "Circuit breaker is open. Requests fail fast. How do you test recovery without traffic?" | Half-open state, synthetic requests |
| 8 | **Capacity**: "Using Little's Law, what's the max RPS with 100 concurrent connections and 15ms P99?" | `RPS = Concurrency / Latency = 100 / 0.015 = 6,667` |
| 9 | **USL**: "At what concurrency does throughput peak if `σ=0.1` (contention) and `κ=0.01` (coherency)?" | `N* = sqrt((1-σ)/κ) = sqrt(0.9/0.01) ≈ 9.5` |
| 10 | **GC**: "P99 spikes every 2min. Gen 2 collections. How to diagnose and fix?" | `DOTNET_GCHeapHardLimit`, allocation analysis |
| 11 | **Deploy**: "Blue-green deploy fails health check. Rolling back causes 30s outage. Root cause?" | Startup probes, readiness vs liveness, R2R warmup |
| 12 | **Cost**: "ClickHouse costs $X/month for hot data. Design cold tier with Iceberg on S3 at 10% cost." | Schema evolution, partition pruning, query federation |

---

## 3 Fintech Capstones

### Capstone A: Flash Sale Platform
**Requirements**: 100x traffic spike, zero oversell, sub-20ms P99
**Architecture**: Pre-allocated inventory tokens, Lua rate limit, partitioned risk, async settlement
**Deliverable**: Working demo + load test (100k RPS) + chaos report

### Capstone B: Cross-Border Payments
**Requirements**: Multi-currency, regulatory reporting, audit trail, 7-year retention
**Architecture**: Iceberg cold tier, schema registry, saga for compliance, PII encryption
**Deliverable**: Data pipeline + replay capability + cost model

### Capstone C: Real-Time Risk Marketplace
**Requirements**: 3rd-party risk models, A/B testing, feature store, <5ms inference
**Architecture**: gRPC risk plugins, feature store (Redis), canary deployment, shadow traffic
**Deliverable**: Plugin framework + model registry + latency benchmarks

---

## Recommended Reading

| Book | Relevance |
|------|-----------|
| *Designing Data-Intensive Applications* (Kleppmann) | Streaming, batch, consistency |
| *Release It!* (Nygard) | Circuit breaker, bulkhead, stability patterns |
| *Concurrency in Practice* (Goetz) | Java concurrency → .NET mapping |
| *The Art of Capacity Planning* (Gunther) | USL, queueing theory, Little's Law |
| *Database Internals* (Petrov) | B-trees, LSM, WAL, PostgreSQL internals |
| *Distributed Systems* (Maarten van Steen) | Consensus, replication, saga |
| *Production-Ready Microservices* (Fong-Jones) | SLOs, error budgets, observability |
| *Pro .NET Memory Management* (Goldshtein) | GC, allocations, spans, PGO |

---

## Certification Checklist

- [ ] All 30 blog posts published
- [ ] All 5 milestones completed with working code
- [ ] All 12 staff defense questions answered in writing
- [ ] 3 capstones deployed to Kubernetes
- [ ] Architecture tests passing (NetArchTest)
- [ ] Benchmarks meeting targets (21K RPS, 13ms P99)
- [ ] Chaos experiments documented (4/4 passing)
- [ ] ADRs for all major decisions (12+)
- [ ] Runbooks for top 10 alerts
- [ ] Cost model validated against cloud provider pricing