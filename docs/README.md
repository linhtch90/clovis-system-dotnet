# Clovis System — Documentation Portal

Welcome to the Clovis System documentation hub. This portal is the single entry point for developers, operators, and researchers who want to understand, extend, or audit this cloud-native financial transaction processing platform.

## What Clovis Is

Clovis System is a production-grade, cloud-native financial transaction processing platform built on **.NET 10**, **ASP.NET Core 10**, **EF Core 10**, **MassTransit 8**, and **Hangfire**. It models the core payment & risk backbone of fintech platforms, handling three competing workloads at global scale:

| Workload | Target | Key Patterns |
|----------|--------|--------------|
| **Synchronous Checkout** | `< 15ms P99`, 20K+ RPS | Lua token-bucket rate limiting, atomic idempotency (`SET NX PX`), parallel risk via structured concurrency, ACID ledger with optimistic locking |
| **Real-Time Event Streaming** | Sub-second freshness | Transactional outbox (`SKIP LOCKED`), Kafka, `Channel<T>` micro-batching, parallel polyglot sinks |
| **High-Throughput Batch** | 22,000+ records/sec | Partitioned jobs, Keyset Seek O(1) pagination, EOD settlement reconciliation, Hangfire scheduling |

**Architecture:** 7 independently deployable microservices + 4 shared platform libraries, all in a single solution with comprehensive observability, Kubernetes/KEDA autoscaling, ReadyToRun + PGO Docker images, and automated chaos/load benchmarks.

---

## Navigation

### 1. Getting Started

| Document | Description | Audience |
|----------|-------------|----------|
| [Developer Guide: Onboarding & Quickstart](docs/developer-guide/01-onboarding-and-quickstart.md) | Toolchain, monorepo layout, zero-Docker builds, booting all services | New contributors |
| [Quick Start](README.md#quick-start) | Clone → build → run → test transaction in one page | Fast evaluation |
| [Business Domain & Scenarios](docs/developer-guide/02-business-domain-and-scenarios.md) | Multi-tenant model, 4 financial invariants, 5 E2E scenarios | Domain onboarding |
| [Codebase Tour](docs/developer-guide/03-codebase-tour.md) | Records, structured concurrency, EF Core compiled models, MassTransit | Engineers |

### 2. Architecture & Governance

| Document | Description | Audience |
|----------|-------------|----------|
| [Architecture Rules](src/Tests/Clovis.ArchitectureTests/ArchitectureRules.cs) | NetArchTest governance: shared libs → services → domain boundaries | Architects |
| [ADR Index](docs/adr/README.md) | Architecture Decision Records (001–005) | Architects |
| [System Design ADRs](docs/developer-guide/05-system-design-adrs.md) | How ADRs are written, reviewed, and linked to commits | Engineers |

### 3. Developer Guides

| Document | Description |
|----------|-------------|
| [01 — Onboarding & Quickstart](docs/developer-guide/01-onboarding-and-quickstart.md) | Toolchain, monorepo layout, zero-Docker builds |
| [02 — Business Domain & Scenarios](docs/developer-guide/02-business-domain-and-scenarios.md) | Multi-tenant model, financial invariants |
| [03 — .NET 10 Codebase Tour](docs/developer-guide/03-codebase-tour.md) | Records, structured concurrency, EF Core compiled models |
| [04 — Extending & Maintaining](docs/developer-guide/04-extending-maintaining.md) | Adding a service, updating ArchitectureRules, conventions |
| [05 — System Design ADRs](docs/developer-guide/05-system-design-adrs.md) | ADR template and review process |
| [06 — Performance, Load & Chaos](docs/developer-guide/06-performance-load-chaos.md) | 5-layer pyramid, BenchmarkDotNet, Simmy chaos, k6 |
| [07 — High Performance Batch](docs/developer-guide/07-high-performance-batch.md) | Keyset seek, partitions, EOD settlement |

### 4. Blog Series (Research Content)

The blog series is where Clovis delivers its highest research value. Each post pairs **queueing theory / distributed systems research** with **concrete .NET 10 implementations**, benchmark results, and trade-off analysis.

| Series | Posts | Theme |
|--------|-------|-------|
| [Series 1: Building .NET Microservices from Scratch](docs/blog-series/00-editorial-roadmap.md) | 8 | Project setup, DDD, observability, resilience, cache, idempotency, outbox, API gateway |
| [Series 2: Cloud-Native Financial Platform](docs/blog-series/00-editorial-roadmap.md) | 6 | Bounded contexts, latency budgets, CQRS, distributed reliability, testing pyramid, day-2 ops |
| [Series 3: .NET 10 & ASP.NET Core 10 Deep Dive](docs/blog-series/00-editorial-roadmap.md) | 6 | Virtual threads equivalent, Lua idempotency, zero dual-writes, Spring Batch equivalent, chaos, agentic engineering |
| [Series 4: Performance Engineering Lab](docs/blog-series/00-editorial-roadmap.md) | 5 | Benchmarking, Little's Law & USL, GC tuning, R2R+PGO, production profiling |
| [Series 5: Production Hardening](docs/blog-series/00-editorial-roadmap.md) | 5 | Schema evolution, multi-tenancy, disaster recovery, security, cost optimization |

**Full roadmap:** [docs/blog-series/00-editorial-roadmap.md](docs/blog-series/00-editorial-roadmap.md)

**Staff curriculum:** [docs/blog-series/01-mastery-curriculum-and-staff-study-guide.md](docs/blog-series/01-mastery-curriculum-and-staff-study-guide.md)

### 5. Diagrams

| Diagram | Description |
|---------|-------------|
| [System Context](docs/diagrams/system-context.puml) | External actors and system boundary |
| [Container Diagram](docs/diagrams/container-diagram.puml) | Services, databases, message broker |
| [Component Diagram](docs/diagrams/component-diagram.puml) | Internal components per service |
| [Data Flow](docs/diagrams/data-flow.mmd) | End-to-end transaction flow |
| [Latency Budget](docs/diagrams/latency-budget.mmd) | 15ms P99 decomposition |
| [Sequence: Checkout](docs/diagrams/sequence-checkout.puml) | Synchronous checkout sequence |
| [Sequence: Settlement](docs/diagrams/sequence-settlement.puml) | EOD settlement sequence |
| [Deployment](docs/diagrams/deployment.puml) | Kubernetes deployment topology |

### 5. Architecture Diagrams

All diagrams are rendered from PlantUML source in [`docs/diagrams/`](docs/diagrams/). Each SVG is embedded below for immediate viewing.

#### C4 Level 1 — System Context

![System Context Diagram](diagrams/system-context.svg)

External actors (Customer, Merchant Portal, Admin/Ops) and external systems (Payment Networks, Risk Data Providers, Observability) interacting with the Clovis Financial Platform boundary.

#### C4 Level 2 — Container Diagram

![Container Diagram](diagrams/container-diagram.svg)

All 7 services, 5 data stores (PostgreSQL, Redis, Kafka, ClickHouse, ScyllaDB), and infrastructure (OpenTelemetry, Grafana/Prometheus/Loki, Hangfire) with their communication patterns.

#### C4 Level 3 — Component Diagram

![Component Diagram](diagrams/component-diagram.svg)

Internal components of Ingestion Service, Risk Engine, Ledger Service, and shared libraries with controller/service/repository boundaries.

#### Kubernetes Deployment

![Deployment Diagram](diagrams/deployment.svg)

K8s cluster with namespaces, services, HPA/KEDA autoscaling rules, and observability stack.

#### Sequence: Synchronous Checkout

![Checkout Sequence Diagram](diagrams/sequence-checkout.svg)

End-to-end checkout flow: idempotency check → parallel risk evaluation → ACID ledger commit → async outbox event publishing.

#### Sequence: EOD Settlement Reconciliation

![Settlement Sequence Diagram](diagrams/sequence-settlement.svg)

End-of-day settlement: Hangfire trigger → partitioned batch processing → MassTransit saga orchestration → tenant settlement reconciliation.

#### Conceptual Diagrams

| Diagram | Description | Blog Post |
|---------|-------------|-----------|
| ![Little's Law](diagrams/littles-law.svg) | L = λ × W queueing theory model | [Series 4 · Part 2](series-4-performance-lab/02-littles-law-usl.md) |
| ![USL Curve](diagrams/usl-curve.svg) | Universal Scalability Law with peak & retrograde regions | [Series 4 · Part 2](series-4-performance-lab/02-littles-law-usl.md) |
| ![Idempotency State Machine](diagrams/idempotency-state-machine.svg) | Redis Lua SET NX PX state transitions | [Series 1 · Part 6](series-1-building-microservices/06-idempotency-at-the-edge.md) |
| ![Transactional Outbox](diagrams/transactional-outbox.svg) | Zero dual-write outbox flow | [Series 1 · Part 7](series-1-building-microservices/07-transactional-outbox.md) |
| ![Structured Concurrency](diagrams/structured-concurrency.svg) | Deadline-bounded parallel execution | [Series 3 · Part 1](series-3-dotnet10-deep-dive/01-virtual-threads-equivalent.md) |
| ![Channel Backpressure](diagrams/channel-backpressure.svg) | Bounded Channel<T> with backpressure | [Series 3 · Part 1](series-3-dotnet10-deep-dive/01-virtual-threads-equivalent.md) |
| ![Two-Tier Cache](diagrams/two-tier-cache.svg) | L1 MemoryCache → L2 Redis → Pub/Sub invalidation | [Series 1 · Part 5](series-1-building-microservices/05-two-tier-cache.md) |
| ![Circuit Breaker](diagrams/circuit-breaker.svg) | CLOSED → OPEN → HALF-OPEN states | [Series 1 · Part 4](series-1-building-microservices/04-resilience-patterns.md) |
| ![Latency Budget](diagrams/latency-budget.svg) | 15ms P99 pipeline decomposition | [Series 2 · Part 2](series-2-fintech-architecture/02-latency-budgets.md) |

#### Source Files

All diagrams are version-controlled as PlantUML (`.puml`) and Mermaid (`.mmd`) source files in [`docs/diagrams/`](docs/diagrams/). Regenerate SVGs with:

```bash
# PlantUML → SVG
plantuml -tsvg docs/diagrams/*.puml

# Mermaid → SVG
mmdc -i docs/diagrams/data-flow.mmd -o docs/diagrams/data-flow.svg
```

See [`docs/diagrams/README.md`](docs/diagrams/README.md) for the full diagram catalog and rendering instructions.

---

## Research Value & Knowledge Transfer

Clovis is designed as a **teaching and research artifact**, not just a codebase. Every architectural decision is:

1. **Theory-backed** — Rooted in distributed systems research (Little's Law, USL, Erlang C, CAP theorem, outbox pattern, saga pattern)
2. **Concrete** — Paired with compilable .NET 10 code, benchmarks, and production configs
3. **Reproducible** — Each blog post links to a tagged commit for exact reproduction
4. **Honest** — Trade-offs, limitations, and anti-patterns are documented alongside benefits

### Research Topics Covered

| Topic | Where | Research Value |
|-------|-------|----------------|
| Little's Law + USL capacity planning | [Series 4, Part 2](docs/blog-series/series-4-performance-lab/02-littles-law-usl.md) | Queueing theory → connection pool sizing → HPA configuration |
| Erlang C M/M/c queueing | [Series 4, Part 2](docs/blog-series/series-4-performance-lab/02-littles-law-usl.md) | Wait-time prediction for worker pool sizing |
| Atomic idempotency with Redis Lua | [Series 1, Part 6](docs/blog-series/series-1-building-microservices/06-idempotency-at-the-edge.md) | `SET NX PX` for exactly-once semantics at the edge |
| Transactional outbox | [Series 1, Part 7](docs/blog-series/series-1-building-microservices/07-transactional-outbox.md) | EF Core + MassTransit, zero dual-write, `SKIP LOCKED` |
| Structured concurrency | [Series 3, Part 1](docs/blog-series/series-3-dotnet10-deep-dive/01-virtual-threads-equivalent.md) | `StructuredTaskScope` for deadline-bounded parallel risk checks |
| Two-tier near-cache | [Series 1, Part 5](docs/blog-series/series-1-building-microservices/05-two-tier-cache.md) | MemoryCache + Redis + Pub/Sub stampede protection |
| GC tuning & PGO/R2R | [Series 4, Parts 3–4](docs/blog-series/series-4-performance-lab/) | Server GC, `DOTNET_GCHeapHardLimit`, ReadyToRun + TieredPGO |
| Chaos engineering | [Series 3, Part 5](docs/blog-series/series-3-dotnet10-deep-dive/05-chaos-engineering.md) | Simmy fault injection, circuit breaker validation |

### Suggested Reading Order

- **New to Clovis:** Quickstart → Codebase Tour → Architecture Rules → Series 1 Parts 1–4
- **Platform engineer:** Series 4 (Performance) + Series 5 (Production Hardening) + Developer Guide 06
- **Architect:** ADR Index + Series 2 (Architecture) + Architecture Rules source
- **Researcher:** Series 4 Part 2 (Little's Law/USL) + Series 1 Parts 6–7 (idempotency/outbox)

---

## Contribution & Governance

- [CONTRIBUTING.md](CONTRIBUTING.md) — Local setup, coding conventions, PR guidelines
- [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) — Community standards
- [CODEOWNERS](CODEOWNERS) — Team ownership by directory
- [PULL_REQUEST_TEMPLATE.md](PULL_REQUEST_TEMPLATE.md) — Required PR checklist
- [RELEASE.md](RELEASE.md) — Release process and versioning
- [CHANGELOG.md](CHANGELOG.md) — Version history

### Conventional Commits

All commits must follow [Conventional Commits](https://www.conventionalcommits.org/):

```
feat: <description>
fix: <description>
docs: <description>
refactor: <description>
test: <description>
chore: <description>
```

---

## Security

See [SECURITY.md](SECURITY.md) for responsible disclosure and built-in security controls (mTLS, secrets rotation, audit logging, ProblemDetails).

---

## License

Distributed under the **MIT License** — see [LICENSE](LICENSE) for details.
