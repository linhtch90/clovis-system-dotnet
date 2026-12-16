# 01 — Onboarding & Quick-Start Guide

## Prerequisites
- **.NET 10 SDK** (preview): `dotnet --version` → `10.0.100-preview.*`
- **Docker & Docker Compose** (for full stack)
- **IDE**: VS Code + C# Dev Kit, or Visual Studio 2022 17.10+, or Rider 2024.2+

## Repository Structure
```
clovis-system-dotnet/
├── ClovisSystem.sln                    # Solution file
├── Directory.Build.props               # Centralized build config (net10, warnings, docs)
├── global.json                         # SDK pinning
├── docker-compose.yml                  # Full local stack
├── deploy/
│   ├── docker/Dockerfile.dotnet10      # Multi-stage R2R + PGO
│   ├── observability/                  # OTel, Loki, Prometheus, Grafana
│   └── k8s/                           # K8s manifests + KEDA
├── src/
│   ├── Shared/                         # 4 Platform Libraries
│   │   ├── Clovis.Common.Domain/       # Records, RiskDecision, RequestContext
│   │   ├── Clovis.Observability/       # Correlation, RFC9457, Polly, OTel
│   │   ├── Clovis.Caching/             # TwoTierNearCache, RedisIdempotency
│   │   └── Clovis.Outbox/              # Transactional Outbox + MassTransit
│   ├── Services/                       # 7 Microservices
│   │   ├── Clovis.EdgeGateway/         # :8080 Rate Limit, Proxy
│   │   ├── Clovis.IngestionService/    # :8081 Idempotency, Orchestration
│   │   ├── Clovis.RiskEngine/          # :8082 Parallel Risk
│   │   ├── Clovis.LedgerService/       # :8083 ACID Ledger
│   │   ├── Clovis.StreamProcessor/     # :8084 Kafka → ClickHouse/Scylla
│   │   ├── Clovis.QueryService/        # :8085 CQRS Reads
│   │   └── Clovis.BatchProcessor/      # :8086 Partitioned Batch
│   └── Tests/
│       ├── Clovis.LoadAndChaosTests/   # BenchmarkDotNet + Chaos
│       └── Clovis.ArchitectureTests/   # NetArchTest governance
└── docs/                               # ADRs, Guides, Blog series
```

## Quick Start (Zero Docker - Unit Tests Only)
```bash
# Restore & build all 12 modules
dotnet restore
dotnet build --configuration Release

# Run unit tests + architecture tests
dotnet test --configuration Release --filter "FullyQualifiedName!~Benchmarks"
dotnet test src/Tests/Clovis.ArchitectureTests --configuration Release
```

## Full Stack (Docker Compose)
```bash
# 1. Start infrastructure (PostgreSQL, Redis, Kafka, ScyllaDB, ClickHouse, Loki, OTel, Prometheus, Grafana)
docker compose up -d

# 2. Verify infrastructure health
docker compose ps
curl localhost:5432  # PostgreSQL
curl localhost:6379  # Redis
curl localhost:9092  # Kafka
curl localhost:8123  # ClickHouse
curl localhost:9042  # ScyllaDB
curl localhost:3100  # Loki
curl localhost:9090  # Prometheus
curl localhost:3000  # Grafana (admin/admin)

# 3. Run services (in separate terminals or via IDE)
dotnet run --project src/Services/Clovis.RiskEngine
dotnet run --project src/Services/Clovis.LedgerService
dotnet run --project src/Services/Clovis.IngestionService
dotnet run --project src/Services/Clovis.StreamProcessor
dotnet run --project src/Services/Clovis.QueryService
dotnet run --project src/Services/Clovis.BatchProcessor
dotnet run --project src/Services/Clovis.EdgeGateway

# 4. Run smoke test
./tests/load-test.sh  # (Create this script)
```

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

**Response (HTTP 202 on first, 200 on replay):**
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

## Observability Access
- **Prometheus**: http://localhost:9090
- **Grafana**: http://localhost:3000 (admin/admin) → Dashboards → Clovis
- **Loki Logs**: http://localhost:3100 (query via Grafana Explore)
- **Jaeger/Tempo**: http://localhost:16686 (if enabled)

## Building Production Images
```bash
# Multi-stage R2R + PGO build
docker build -f deploy/docker/Dockerfile.dotnet10 \
  --build-arg SERVICE_NAME=Clovis.EdgeGateway \
  -t clovis-edge-gateway:latest .
```

## Running Benchmarks
```bash
# Throughput benchmark (10k concurrent)
dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job ThroughputBenchmark

# Latency benchmark
dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job LatencyBenchmark

# Batch benchmark (50k items)
dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job BatchBenchmark
```

## Architecture Tests
```bash
dotnet test src/Tests/Clovis.ArchitectureTests -c Release
```

## Next Steps
- [02 — Business Domain & Scenarios](02-business-domain-and-scenarios.md)
- [03 — Codebase Tour](03-codebase-tour.md)
- [04 — Extending & Maintaining](04-extending-maintaining.md)
- [05 — System Design & ADRs](05-system-design-adrs.md)
- [06 — Performance, Load & Chaos Testing](06-performance-load-chaos.md)
- [07 — High-Performance Batch Processing](07-high-performance-batch.md)