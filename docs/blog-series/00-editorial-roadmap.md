# Clovis System — Technical Blog Series (30 Posts)

## Series 1: Building .NET Microservices from Scratch (8 Posts)

| Part | Title | Focus |
|------|-------|-------|
| 1 | **Project Setup: Monorepo, Directory.Build.props, Centralized Versioning** | Solution structure, SDK pinning, build conventions |
| 2 | **Domain-Driven Design: Records, Sealed Hierarchies, AsyncLocal Context** | `Clovis.Common.Domain`, ubiquitous language |
| 3 | **Observability First: Correlation, RFC 9457, OpenTelemetry, Serilog** | `Clovis.Observability`, middleware, ProblemDetails |
| 4 | **Resilience Patterns: Polly Circuit Breaker, Bulkhead, Timeout, Retry** | `ClovisResilienceRegistry`, standard handler |
| 5 | **Two-Tier Near-Cache: MemoryCache + Redis + Pub/Sub Invalidation** | `TwoTierNearCache`, stampede protection |
| 6 | **Idempotency at the Edge: Atomic Redis Lua SET NX PX** | `RedisIdempotencyService`, 24hr replay |
| 7 | **Transactional Outbox: EF Core + MassTransit, Zero Dual-Write** | `Clovis.Outbox`, `FOR UPDATE SKIP LOCKED` |
| 8 | **API Gateway: YARP Reverse Proxy + Per-Tenant Rate Limiting** | `Clovis.EdgeGateway`, Lua token bucket |

## Series 2: Cloud-Native Financial Platform Architecture (6 Posts)

| Part | Title | Focus |
|------|-------|-------|
| 1 | **Bounded Contexts & Monorepo Governance** | Service boundaries, NetArchTest rules |
| 2 | **Latency Budgets: 15ms P99 Decomposition** | RateLimit(0.5) + Idempotency(1) + Risk(5) + Ledger(8) |
| 3 | **Practical CQRS & Polyglot Persistence** | ClickHouse OLAP, ScyllaDB telemetry, PostgreSQL ACID |
| 4 | **Distributed Reliability Without 2PC** | Outbox pattern, saga orchestration, eventual consistency |
| 5 | **Five-Layer Zero-Docker Testing Pyramid** | Unit → Integration → Contract → Benchmark → Chaos |
| 6 | **Day 2 Operations: Kubernetes, AppCDS-equivalent, Autoscaling** | R2R+PGO Docker, HPA, KEDA, CronJob |

## Series 3: .NET 10 & ASP.NET Core 10 Deep Dive (6 Posts)

| Part | Title | Focus |
|------|-------|-------|
| 1 | **Farewell Reactive: 23K RPS with Virtual Threads Equivalent** | `Task`/`ValueTask`, ThreadPool, structured concurrency |
| 2 | **Atomic Lua Idempotency & Near-Cache in .NET** | `StackExchange.Redis` Lua, `MemoryCache`, `Channel<T>` |
| 3 | **Zero Dual-Writes: Outbox Pattern with EF Core & MassTransit** | Transactional outbox, exactly-once, saga |
| 4 | **Spring Batch 6 Equivalent: Virtual Thread Partitions + Keyset Seek** | `BucketRangePartitioner`, `KeysetStagingItemReader`, Hangfire |
| 5 | **Chaos Engineering: Flash Sales & Resilience with Polly** | Simmy fault injection, circuit breaker, timeout cancellation |
| 6 | **Agentic Engineering: AI-Assisted Development in Production** | Copilot, architecture tests, automated ADRs |

## Series 4: Performance Engineering & JVM/.NET Profiling Lab (5 Posts)

| Part | Title | Focus |
|------|-------|-------|
| 1 | **Benchmarking .NET 10: BenchmarkDotNet, HdrHistogram, ETW/perf** | Throughput, latency, allocations, GC |
| 2 | **Little's Law & USL: Capacity Planning for 20K RPS** | Concurrency, latency, throughput math |
| 3 | **Generational GC / ZGC Equivalent: .NET GC Tuning** | Server GC, `DOTNET_GCHeapHardLimit`, PGO |
| 4 | **ReadyToRun + PGO: .NET's AppCDS Equivalent** | Crossgen2, TieredPGO, Docker multi-stage |
| 5 | **Production Profiling: Flamegraphs, ETW, Linux perf** | CPU, memory, lock contention, allocation |

## Series 5: Advanced Topics & Production Hardening (5 Posts)

| Part | Title | Focus |
|------|-------|-------|
| 1 | **Schema Evolution: EF Core Migrations, ClickHouse ALTER, ScyllaDB TWCS** | Zero-downtime deployments |
| 2 | **Multi-Tenant Isolation: Rate Limits, Resource Quotas, Noisy Neighbor** | Per-tenant config, KEDA scaling |
| 3 | **Disaster Recovery: RPO=0, Backup/Restore, Cross-Region** | Outbox replay, settlement re-run |
| 4 | **Security Hardening: mTLS, Secrets Rotation, Audit Logging** | Certificate manager, Vault, ProblemDetails |
| 5 | **Cost Optimization: Right-Sizing, Spot Instances, Cold Tier** | Iceberg on S3, ScyllaDB TWCS, ClickHouse TTL |

---

## Publication Cadence
- **1 post/week** → ~30 weeks
- **Cross-post**: Dev.to, GitHub Discussions, LinkedIn
- **Code samples**: Each post links to tagged commit in repo
- **Discussion**: GitHub Discussions category per series

## Post Template
```markdown
---
title: "Part X: Title"
series: "Series N: Name"
tags: [.net10, microservices, clovis, performance]
---

## TL;DR
One-paragraph summary with key metrics.

## Context
Why this matters for financial platforms.

## Implementation
Code snippets with explanations.

## Benchmarks/Proof
Numbers, charts, flamegraphs.

## Trade-offs
What we gained, what we lost.

## Next Steps
Link to next post.
```