# 01 — Onboarding & Quick-Start Guide

Welcome to Clovis System! This guide will get you from zero to running your first transaction in minutes. Whether you're a new contributor, platform engineer, or architect, start here.

## Prerequisites

| Tool | Version | Purpose |
|------|---------|---------|
| **.NET 10 SDK** | 10.0.x | Build and run services |
| **Docker & Docker Compose** | Latest | Full local infrastructure stack |
| **IDE** | VS Code + C# Dev Kit, Visual Studio 2022 17.10+, or Rider 2024.2+ | Code editing and debugging |
| **curl** | Any | Smoke test API endpoints |

## Repository Structure

![System Context Diagram](../../diagrams/system-context.svg)

```
clovis-system-dotnet/
├── ClovisSystem.sln                    # Solution file (12 projects)
├── Directory.Build.props               # Centralized build config (net10, warnings, XML docs)
├── global.json                         # SDK pinning (.NET 10)
├── docker-compose.yml                  # Full local stack (all infrastructure)
├── deploy/
│   ├── docker/Dockerfile.dotnet10      # Multi-stage R2R + PGO Docker build
│   ├── observability/                  # OTel, Loki, Prometheus, Grafana configs
│   └── k8s/                           # Kubernetes manifests + KEDA autoscaling
├── src/
│   ├── Shared/                         # 4 Platform Libraries (zero service references)
│   │   ├── Clovis.Common.Domain/       # Records, RiskDecision, RequestContext (AsyncLocal)
│   │   ├── Clovis.Observability/       # Correlation middleware, RFC 9457, OTel, Serilog
│   │   ├── Clovis.Caching/             # TwoTierNearCache, RedisIdempotency
│   │   └── Clovis.Outbox/              # Transactional Outbox + MassTransit
│   ├── Services/                       # 7 Independently Deployable Microservices
│   │   ├── Clovis.EdgeGateway/         # :8080 Rate Limit, YARP Proxy
│   │   ├── Clovis.IngestionService/    # :8081 Idempotency, Orchestration
│   │   ├── Clovis.RiskEngine/          # :8082 Parallel Risk Evaluation
│   │   ├── Clovis.LedgerService/       # :8083 ACID Ledger (System of Record)
│   │   ├── Clovis.StreamProcessor/     # :8084 Kafka → ClickHouse/ScyllaDB
│   │   ├── Clovis.QueryService/        # :8085 CQRS Read Models
│   │   └── Clovis.BatchProcessor/      # :8086 Partitioned Batch, EOD Settlement
│   └── Tests/
│       ├── Clovis.LoadAndChaosTests/   # BenchmarkDotNet + Chaos (Simmy)
│       └── Clovis.ArchitectureTests/   # NetArchTest governance rules
└── docs/                               # ADRs, Developer Guides, Blog Series
```

## Quick Start (Zero Docker — Unit Tests Only)

```bash
# 1. Restore all packages
dotnet restore ClovisSystem.sln

# 2. Build in Release mode (warnings as errors)
dotnet build ClovisSystem.sln --configuration Release

# 3. Run unit tests (excludes benchmarks)
dotnet test ClovisSystem.sln --configuration Release --filter "FullyQualifiedName!~Benchmarks"

# 4. Run architecture governance tests (NetArchTest)
dotnet test src/Tests/Clovis.ArchitectureTests --configuration Release
```

**Expected:** All tests pass, 0 errors, 0 warnings.

## Full Stack (Docker Compose)

```bash
# 1. Start all infrastructure (PostgreSQL, Redis, Kafka, ScyllaDB, ClickHouse, Loki, OTel, Prometheus, Grafana)
docker compose up -d

# 2. Verify infrastructure is healthy
docker compose ps

# 3. Run services (each in its own terminal, or use your IDE's multi-project launch)
dotnet run --project src/Services/Clovis.EdgeGateway
dotnet run --project src/Services/Clovis.IngestionService
dotnet run --project src/Services/Clovis.RiskEngine
dotnet run --project src/Services/Clovis.LedgerService
dotnet run --project src/Services/Clovis.StreamProcessor
dotnet run --project src/Services/Clovis.QueryService
dotnet run --project src/Services/Clovis.BatchProcessor
```

## Request Lifecycle

Understand how a transaction flows through the system:

![Request Lifecycle — Checkout Flow End-to-End](../../diagrams/request-lifecycle.svg)

## Sample Transaction

```bash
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

**Response (HTTP 202 on first request, 200 on idempotent replay):**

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

## Troubleshooting

| Problem | Likely Cause | Fix |
|---------|-------------|-----|
| `dotnet restore` fails | .NET 10 SDK not installed | Install from https://dotnet.microsoft.com |
| `Connection refused` on PostgreSQL | Docker Compose not running | `docker compose up -d` |
| `429 Too Many Requests` | Rate limit exceeded | Wait, or check `X-Tenant-Id` header |
| `409 Conflict` on retry | In-flight idempotency key | Wait for first request to complete (~5s) |
| Architecture test fails | Missing XML docs on public types | Add `/// <summary>` to all public types |
| Build warning treated as error | Unused variable, nullable issue | Fix warning — `TreatWarningsAsErrors=true` |

## Observability Access

| Tool | URL | Credentials |
|------|-----|-------------|
| **Prometheus** | http://localhost:9090 | — |
| **Grafana** | http://localhost:3000 | admin / admin |
| **Loki Logs** | http://localhost:3100 | Query via Grafana Explore |
| **Tempo (Traces)** | http://localhost:3200 | Query via Grafana |

## Building Production Images

```bash
# Multi-stage R2R + PGO build (optimized for production)
docker build -f deploy/docker/Dockerfile.dotnet10 \
  --build-arg SERVICE_NAME=Clovis.EdgeGateway \
  -t clovis-edge-gateway:latest .
```

## Running Benchmarks

```bash
# Throughput benchmark (10k concurrent requests)
dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job ThroughputBenchmark

# Latency benchmark (P50/P95/P99)
dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job LatencyBenchmark

# Batch benchmark (50k items)
dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job BatchBenchmark
```

## Architecture Tests

```bash
# Run NetArchTest governance rules
dotnet test src/Tests/Clovis.ArchitectureTests -c Release
```

## Next Steps

- [02 — Business Domain & Scenarios](02-business-domain-and-scenarios.md) — Domain model, invariants, E2E scenarios
- [03 — Codebase Tour](03-codebase-tour.md) — .NET 10 patterns, service code walkthrough
- [04 — Extending & Maintaining](04-extending-maintaining.md) — Add services, risk checks, batch jobs
- [05 — System Design & ADRs](05-system-design-adrs.md) — Architecture decisions, capacity planning
- [06 — Performance, Load & Chaos Testing](06-performance-load-chaos.md) — Testing pyramid, benchmarks, chaos
- [07 — High-Performance Batch Processing](07-high-performance-batch.md) — EOD settlement, partitioning