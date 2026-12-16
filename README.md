<div align="center">

# Clovis System

### Cloud-Native Financial Transaction, Risk Intelligence, High-Speed Batch & Petabyte Telemetry Platform

[![CI Build & Benchmarks](https://github.com/linhtch90/clovis-system-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/linhtch90/clovis-system-dotnet/actions/workflows/ci.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
[![ASP.NET Core 10](https://img.shields.io/badge/ASP.NET%20Core-10-512BD4?logo=asp.net&logoColor=white)](https://dotnet.microsoft.com/en-us/apps/aspnet)
[![EF Core 10](https://img.shields.io/badge/EF%20Core-10-512BD4?logo=entityframework&logoColor=white)](https://learn.microsoft.com/ef/core/)
[![MassTransit 8](https://img.shields.io/badge/MassTransit-8-FF6B35?logo=rabbitmq&logoColor=white)](https://masstransit.io/)
[![Hangfire](https://img.shields.io/badge/Hangfire-1.8-0078D4?logo=hangfire&logoColor=white)](https://www.hangfire.io/)
[![License: MIT](https://img.shields.io/badge/License-MIT-2563EB.svg)](LICENSE)

[**Overview**](#overview) •
[**Benchmarks**](#benchmarks) •
[**Architecture**](#architecture) •
[**Services**](#services) •
[**Quick Start**](#quick-start) •
[**Documentation**](#documentation) •
[**Contributing**](CONTRIBUTING.md)

</div>

---

## Overview

**Clovis System** is a production-grade, cloud-native financial transaction processing platform built on **.NET 10**, **ASP.NET Core 10**, **EF Core 10**, **MassTransit 8**, and **Hangfire**. It models the core payment & risk backbone of fintech platforms like Stripe, Adyen, or Uber/Grab—handling three competing workloads at global scale:

| Workload | Target | Key Patterns |
|----------|--------|--------------|
| **Synchronous Checkout** | `< 15ms P99`, 20K+ RPS | Lua token-bucket rate limiting, atomic idempotency (`SET NX PX`), parallel risk via structured concurrency, ACID ledger with optimistic locking |
| **Real-Time Event Streaming** | Sub-second freshness | Transactional outbox (`SKIP LOCKED`), Kafka, `Channel<T>` micro-batching, parallel polyglot sinks (ClickHouse, ScyllaDB, Redis Pub/Sub) |
| **High-Throughput Batch** | 22,000+ records/sec | Partitioned jobs, Keyset Seek O(1) pagination, EOD settlement reconciliation, Hangfire scheduling, MassTransit saga |

**Architecture:** 7 independently deployable microservices + 4 shared platform libraries, all in a single solution with comprehensive observability (OpenTelemetry, Prometheus, Grafana, Loki), Kubernetes/KEDA autoscaling, ReadyToRun + PGO Docker images, and automated chaos/load benchmarks.

---

## Benchmarks

Every benchmark and chaos experiment runs automatically in CI:

| Benchmark | Workload | Target (from Java baseline) |
|-----------|----------|----------------------------|
| **Throughput** | 10K concurrent transactions through Rate Limit → Idempotency → 3-way Risk → Ledger | 21,186 – 23,500+ req/sec<br>P50: ~0.6ms • P95: ~7.8ms • P99: ~13.6ms |
| **Latency** | 1K iterations of idempotency acquire/complete | P50 < 1ms, P99 < 5ms |
| **Batch Throughput** | 50K items + 20 poison pills across 8 partitions | 22,311 records/sec (2.24s total) |
| **EOD Reconciliation** | 5-tenant settlement | 139ms (100% DLQ isolation) |

Run locally:
```bash
dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job ThroughputBenchmark
dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job LatencyBenchmark
dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job BatchBenchmark
```

---

## Architecture

```
┌─────────────┐     ┌─────────────┐     ┌─────────────┐     ┌─────────────┐
│   Client    │────▶│ EdgeGateway │────▶│ Ingestion   │────▶│ RiskEngine  │
│             │     │ :8080       │     │ :8081       │     │ :8082       │
└─────────────┘     │ Rate Limit  │     │ Idempotency │     │ Parallel    │
                    │ Lua Token   │     │ Orchestrate │     │ 3 checks    │
                    └─────────────┘     └──────┬──────┘     └──────┬──────┘
                                               │                 │
                    ┌─────────────┐            │                 │
                    │  Ledger     │◀───────────┘                 │
                    │  :8083      │                              │
                    │  ACID +     │                              │
                    │  Outbox     │                              │
                    └──────┬──────┘                              │
                           │                                     │
                           ▼                                     ▼
                    ┌─────────────┐                      ┌─────────────┐
                    │   Kafka     │                      │  StreamProc │
                    │  (Outbox)   │─────────────────────▶│  :8084      │
                    └─────────────┘   ValidatedTxnEvent  │  MicroBatch │
                                                       │  ClickHouse │
                                                       │  ScyllaDB   │
                                                       │  Redis Inv  │
                                                       └──────┬──────┘
                                                              │
                                         ┌────────────────────┘
                                         ▼
                                  ┌─────────────┐     ┌─────────────┐
                                  │  QuerySvc   │     │BatchProcessor│
                                  │  :8085      │     │  :8086       │
                                  │ ClickHouse  │     │ 8 VT Parts   │
                                  │ ScyllaDB    │     │ Keyset Seek  │
                                  │ Near-Cache  │     │ EOD + Hangfire│
                                  └─────────────┘     └─────────────┘
```

---

## Services

| Service | Port | Role | Key Tech |
|---------|------|------|----------|
| **EdgeGateway** | 8080 | API Gateway, per-tenant rate limiting | YARP, Lua token bucket, Polly |
| **IngestionService** | 8081 | Fast-path orchestration, idempotency | Redis Lua `SET NX PX`, MassTransit |
| **RiskEngine** | 8082 | Sub-5ms parallel risk evaluation | `StructuredTaskScope`, Redis velocity, MemoryCache rules |
| **LedgerService** | 8083 | ACID financial system of record | EF Core 10, optimistic locking, transactional outbox |
| **StreamProcessor** | 8084 | Kafka consumer, polyglot sinks | `Channel<T>` micro-batch, ClickHouse HTTP, ScyllaDB CQL |
| **QueryService** | 8085 | CQRS read API (OLAP + telemetry) | ClickHouse `quantile`, ScyllaDB daily partitions, Near-Cache |
| **BatchProcessor** | 8086 | Partitioned batch, EOD settlement | Keyset Seek, MassTransit saga, Hangfire cron |

**Shared Libraries:**
- `Clovis.Common.Domain` — Records, sealed `RiskDecision`, `AsyncLocal<RequestContext>`
- `Clovis.Observability` — Correlation middleware, RFC 9457 ProblemDetails, Polly metrics, OTel/Serilog
- `Clovis.Caching` — TwoTierNearCache (MemoryCache + Redis), Pub/Sub invalidation, Lua idempotency
- `Clovis.Outbox` — Transactional outbox (EF Core + MassTransit), `SKIP LOCKED` relay

---

## Quick Start

### Prerequisites
- **.NET 10 SDK** (preview): `dotnet --version` → `10.0.100-preview.*`
- **Docker & Docker Compose** (for full stack)
- **IDE**: VS Code + C# Dev Kit, Visual Studio 2022 17.10+, or Rider 2024.2+

### Zero-Docker (Unit Tests Only)
```bash
git clone https://github.com/linhtch90/clovis-system-dotnet.git
cd clovis-system-dotnet

dotnet restore
dotnet build -c Release

# Unit tests + architecture governance
dotnet test -c Release --filter "FullyQualifiedName!~Benchmarks"
dotnet test src/Tests/Clovis.ArchitectureTests -c Release
```

### Full Stack (Docker Compose)
```bash
# 1. Start infrastructure (PostgreSQL, Redis, Kafka, ScyllaDB, ClickHouse, Loki, OTel, Prometheus, Grafana)
docker compose up -d

# 2. Verify infrastructure
docker compose ps
curl localhost:5432  # PostgreSQL
curl localhost:6379  # Redis
curl localhost:9092  # Kafka
curl localhost:8123  # ClickHouse
curl localhost:9042  # ScyllaDB
curl localhost:3100  # Loki
curl localhost:9090  # Prometheus
curl localhost:3000  # Grafana (admin/admin)

# 3. Run services (separate terminals or IDE)
dotnet run --project src/Services/Clovis.RiskEngine
dotnet run --project src/Services/Clovis.LedgerService
dotnet run --project src/Services/Clovis.IngestionService
dotnet run --project src/Services/Clovis.StreamProcessor
dotnet run --project src/Services/Clovis.QueryService
dotnet run --project src/Services/Clovis.BatchProcessor
dotnet run --project src/Services/Clovis.EdgeGateway

# 4. Test transaction
curl -i -X POST http://localhost:8080/api/v1/transactions \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: tenant-acme" \
  -H "Idempotency-Key: checkout-2026-0001" \
  -d '{
    "accountId": "acc-customer-101",
    "counterpartyId": "merchant-store-99",
    "amount": 149.99,
    "currency": "USD",
    "region": "US-EAST",
    "deviceFingerprint": "ios-device-verified-01",
    "metadata": { "orderId": "ORD-9981" }
  }'
```

**Response (HTTP 202 first, 200 on replay):**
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

### Observability
- **Prometheus**: http://localhost:9090
- **Grafana**: http://localhost:3000 (admin/admin) → Dashboards → Clovis
- **Loki Logs**: http://localhost:3100 (query via Grafana Explore)

### Build Production Images
```bash
docker build -f deploy/docker/Dockerfile.dotnet10 \
  --build-arg SERVICE_NAME=Clovis.EdgeGateway \
  -t clovis-edge-gateway:latest .
```

---

## Documentation

| Document | Description |
|----------|-------------|
| [01 — Onboarding & Quickstart](docs/developer-guide/01-onboarding-and-quickstart.md) | Toolchain, monorepo layout, zero-Docker builds, booting all services |
| [02 — Business Domain & Scenarios](docs/developer-guide/02-business-domain-and-scenarios.md) | Multi-tenant model, 4 financial invariants, 5 E2E scenarios |
| [03 — .NET 10 Codebase Tour](docs/developer-guide/03-codebase-tour.md) | Records, structured concurrency, EF Core compiled models, MassTransit |
| [06 — Performance, Load & Chaos](docs/developer-guide/06-performance-load-chaos.md) | 5-layer pyramid, BenchmarkDotNet, Simmy chaos, k6, runbooks |
| [ADR 001: MassTransit/Hangfire Split](docs/adr/001-mass-transit-hangfire-split.md) | Background processing responsibility boundary |
| [ADR 002: EF Core 10 as Primary ORM](docs/adr/002-ef-core-orm.md) | Compiled models, hot-path optimization |
| [ADR 003: Classic Controllers](docs/adr/003-classic-controllers.md) | Why not Minimal APIs |
| [ADR 004: Messaging & Scheduling](docs/adr/004-messaging-scheduling.md) | MassTransit for events, Hangfire for cron |
| [ADR 005: Two-Tier Near-Cache](docs/adr/005-two-tier-cache.md) | MemoryCache + Redis + Pub/Sub invalidation |

**Blog Series (30 posts planned):**
- [Series 1: Building .NET Microservices from Scratch](docs/blog-series/00-editorial-roadmap.md) (8 posts)
- [Series 2: Cloud-Native Financial Platform](docs/blog-series/00-editorial-roadmap.md) (6 posts)
- [Series 3: .NET 10 & ASP.NET Core 10 Deep Dive](docs/blog-series/00-editorial-roadmap.md) (6 posts)
- [Series 4: Performance Engineering Lab](docs/blog-series/00-editorial-roadmap.md) (5 posts)
- [Series 5: Production Hardening](docs/blog-series/00-editorial-roadmap.md) (5 posts)

**Master Curriculum:** [Staff Engineering Syllabus](docs/blog-series/01-mastery-curriculum-and-staff-study-guide.md) — 5 milestones, 12 defense Q&As, 3 fintech capstones.

---

## Research & Further Reading

Clovis is designed as a **teaching and research artifact**, not just a codebase. Every architectural decision is rooted in distributed systems research, paired with compilable .NET 10 code, benchmarks, and production configs.

### Core Research Topics

| Topic | Source | Where in Clovis |
|-------|--------|-----------------|
| **Little's Law** (`L = λ × W`) | John Little, 1961 | [Series 4 · Part 2](docs/blog-series/series-4-performance-lab/02-littles-law-usl.md) — connection pool sizing, HPA |
| **Universal Scalability Law (USL)** | Neil Gunther, 1993 | [Series 4 · Part 2](docs/blog-series/series-4-performance-lab/02-littles-law-usl.md) — optimal concurrency, retrograde point |
| **Erlang C (M/M/c queueing)** | Agner Krarup Erlang, 1917 | [Series 4 · Part 2](docs/blog-series/series-4-performance-lab/02-littles-law-usl.md) — wait-time prediction |
| **CAP Theorem** | Eric Brewer, 2000 | [Series 2 · Part 4](docs/blog-series/series-2-fintech-architecture/04-distributed-reliability.md) — eventual consistency |
| **Transactional Outbox** | Various (Microservices patterns) | [Series 1 · Part 7](docs/blog-series/series-1-building-microservices/07-transactional-outbox.md) — EF Core + MassTransit, zero dual-write |
| **Saga Pattern** | Various (Microservices patterns) | [Series 3 · Part 3](docs/blog-series/series-3-dotnet10-deep-dive/03-zero-dual-writes.md) — EOD settlement saga |
| **Idempotency (`SET NX PX`)** | Redis atomic operations | [Series 1 · Part 6](docs/blog-series/series-1-building-microservices/06-idempotency-at-the-edge.md) — exactly-once at the edge |
| **Structured Concurrency** | Various (structured parallelism) | [Series 3 · Part 1](docs/blog-series/series-3-dotnet10-deep-dive/01-virtual-threads-equivalent.md) — `StructuredTaskScope` |
| **Two-Tier Near-Cache** | Various (cache hierarchies) | [Series 1 · Part 5](docs/blog-series/series-1-building-microservices/05-two-tier-cache.md) — MemoryCache + Redis + Pub/Sub |
| **GC Tuning / PGO / R2R** | .NET runtime team | [Series 4 · Parts 3–4](docs/blog-series/series-4-performance-lab/) — Server GC, `DOTNET_GCHeapHardLimit`, ReadyToRun + TieredPGO |
| **Chaos Engineering** | Netflix Chaos Monkey | [Series 3 · Part 5](docs/blog-series/series-3-dotnet10-deep-dive/05-chaos-engineering.md) — Simmy fault injection |

### Recommended External Reading

These references informed Clovis's design and are cited throughout the blog series:

- **Designing Data-Intensive Applications** — Martin Kleppmann (distributed systems, consistency, stream processing)
- **Release It!** — Michael T. Nygard (production readiness, stability patterns, circuit breakers)
- **Building Microservices** — Sam Newman (service boundaries, communication, deployment)
- **Domain-Driven Design** — Eric Evans (ubiquitous language, bounded contexts, aggregates)
- **The Practice of System and Network Administration** — Limoncelli et al. (capacity planning, monitoring)
- **Universal Scalability Law** — Neil Gunther (quantitative scalability modeling)
- **Little's Law** — John D. C. Little (queueing theory foundation)

### Reproducibility

Each blog post links to a tagged commit for exact reproduction. Look for the "Reproducible at" link at the end of each post, or browse [GitHub Releases](https://github.com/linhtch90/clovis-system-dotnet/releases) for tagged versions.

---


## Kubernetes Deployment

```bash
# Apply namespace, config, secrets
kubectl apply -f deploy/k8s/clovis-namespace-config.yaml
kubectl apply -f deploy/k8s/rbac.yaml

# Deploy services with HPA
kubectl apply -f deploy/k8s/edge-gateway-deployment.yaml
kubectl apply -f deploy/k8s/core-services-deployment.yaml
kubectl apply -f deploy/k8s/stream-query-deployment.yaml
kubectl apply -f deploy/k8s/batch-processor-deployment.yaml

# KEDA scalers (Kafka lag, Prometheus metrics)
kubectl apply -f deploy/k8s/keda-scalers.yaml
```

**Key K8s Features:**
- **HPA**: CPU + custom metrics (RPS, Kafka lag)
- **KEDA**: `kafka` scaler for StreamProcessor, `prometheus` for ingestion
- **CronJob**: EOD settlement at `00:15 UTC`
- **ReadyToRun + PGO**: Multi-stage Dockerfile for fast cold starts

---

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for:
- Local setup and coding conventions
- Architectural governance rules (NetArchTest)
- PR guidelines and review process

---

## License

Distributed under the **MIT License** — see [LICENSE](LICENSE) for details.

---

## Security

See [SECURITY.md](SECURITY.md) for responsible disclosure and built-in security controls.