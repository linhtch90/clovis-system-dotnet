---
title: "Part 2: Little's Law & Universal Scalability Law — Capacity Planning for 20K RPS"
series: "Series 4: Performance Engineering & .NET Profiling Lab"
tags: [.net10, capacity-planning, littles-law, usl, queueing-theory, scalability, performance]
date: 2026-05-28
---

# Little's Law & Universal Scalability Law — Capacity Planning for 20K RPS

## TL;DR

Apply queueing theory (Little's Law) and the Universal Scalability Law (USL) to calculate exact capacity requirements for 20K+ RPS with 15ms P99 latency in the Clovis checkout pipeline. This post derives the math from first principles, connects it to concrete .NET 10 configuration (connection pools, HTTP clients, KEDA autoscaling), and provides a reproducible capacity planning worksheet.

**Reproducible at:** [`release-v1.0.0`](https://github.com/linhtch90/clovis-system-dotnet/releases/tag/v1.0.0)

---

## 1. Problem Statement

Clovis processes financial transactions through a synchronous checkout pipeline:

```
Client → Edge Gateway → Idempotency → Risk Engine → Ledger → Response
```

The SLA is **15ms P99** at **20,000 RPS**. Before provisioning infrastructure, we must answer:

- How many concurrent requests will be in flight at peak load?
- How many connection pool slots does each service need?
- At what concurrency does adding workers stop helping (or hurt)?
- How many Kubernetes replicas per service?

These are not guesswork questions. Queueing theory gives exact answers.

---

## 2. Little's Law — The Foundation

### 2.1 The Formula

**Little's Law** (John D. C. Little, 1961) states that for any stable system in steady state:

```
L = λ × W
```

| Symbol | Meaning | Units |
|--------|---------|-------|
| **L** | Average number of requests in the system (concurrency) | requests |
| **λ** (lambda) | Average arrival rate (throughput) | requests/second |
| **W** | Average time a request spends in the system (latency) | seconds |

Little's Law is remarkable because it holds **regardless of**:
- The arrival process distribution
- The service time distribution
- The number of servers
- The scheduling discipline

It applies to the whole system or any subsystem (a single service, a connection pool, a thread pool).

### 2.2 Visual Model

![Little's Law Visual Model](../../diagrams/littles-law.svg)

### 2.3 Applying to Clovis Checkout

Given our SLA targets:

| Parameter | Value | Derivation |
|-----------|-------|------------|
| **λ** (throughput) | 20,000 req/sec | SLA target |
| **W** (P99 latency) | 15ms = 0.015 sec | SLA target |
| **L** (concurrency) | **300** | 20,000 × 0.015 |

```
L = 20,000 × 0.015 = 300 concurrent requests
```

**Capacity Planning Rule:** Provision **2× headroom** → **600 concurrent connections** across the pipeline.

### 2.4 Connection Pool Sizing

Each concurrent request may hold a database connection or HTTP connection. Using Little's Law, we size pools per service:

```csharp
// PostgreSQL (Npgsql) — LedgerService
services.AddDbContext<LedgerDbContext>(options =>
    options.UseNpgsql(connectionString, npgsql =>
        npgsql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(5), null))
    .EnableSensitiveDataLogging(false));

// Connection string: pool sized for 600 concurrent requests with 2× headroom
"Host=postgres;Database=clovis;Username=postgres;Password=postgres;
 Pooling=true;MinPoolSize=100;MaxPoolSize=600;"

// HTTP Client (HttpClientFactory) — Edge Gateway downstream calls
services.AddHttpClient("risk-engine", c =>
    c.BaseAddress = new Uri("http://risk-engine:8082/"))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        MaxConnectionsPerServer = 200,
        EnableMultipleHttp2Connections = true
    });
```

**Why 600 not 300?** Little's Law gives the *average* concurrency. Traffic bursts, GC pauses, and slow downstream calls can push instantaneous concurrency above the average. The 2× headroom absorbs variance without queueing collapse.

---

## 3. Universal Scalability Law (USL)

### 3.1 The Formula

Little's Law tells us *how much* concurrency we need. The **Universal Scalability Law** (Neil Gunther, 1993) tells us *how capacity scales* as we add workers:

```
C(N) = N / (1 + σ(N−1) + κN(N−1))
```

| Symbol | Meaning |
|--------|---------|
| **C(N)** | Relative capacity at N workers (normalized to 1 worker = 1.0) |
| **N** | Number of concurrent workers/threads |
| **σ** (sigma) | Contention coefficient — serialization overhead (locks, thread contention) |
| **κ** (kappa) | Coherency coefficient — cache coherency overhead (invalidations, cross-node communication) |

### 3.2 Visual Model

![USL Curve](../../diagrams/usl-curve.svg)

The curve has three regions:

1. **Linear Scaling** (low N): Capacity grows proportionally with workers. Contention and coherency are negligible.
2. **Diminishing Returns** (medium N): σ and κ begin to dominate. Each additional worker adds less capacity.
3. **Retrograde** (high N): Adding workers *reduces* capacity. Coherency overhead (cache invalidation, lock contention) exceeds useful work.

### 3.3 Measuring σ and κ

Run load tests at increasing concurrency and fit the USL curve:

| N (workers) | Throughput (RPS) |
|-------------|------------------|
| 1 | 2,100 |
| 2 | 4,100 |
| 4 | 8,000 |
| 8 | 15,500 |
| 16 | 22,000 |
| 32 | 23,500 |
| 64 | 23,000 |
| 128 | 21,000 |

Fit using least squares (Python/R/Math.NET):

```csharp
var (sigma, kappa) = FitUSL(results);
// Typical values for .NET: σ ≈ 0.1, κ ≈ 0.01
```

### 3.4 USL Predictions for Clovis

With σ=0.1, κ=0.01:

| Metric | Value | Formula |
|--------|-------|---------|
| **Optimal Concurrency** | N* ≈ 10 workers | `√((1−σ)/κ) = √(0.9/0.01)` |
| **Peak Throughput** | ~23,500 RPS | Single-thread × C(N*) |
| **Retrograde Point** | > 100 workers | Throughput starts dropping |

**Practical implication:** Configure 10 workers per RiskEngine instance. Beyond that, you're wasting resources and potentially reducing throughput.

### 3.5 Capacity Planning Worksheet

| Component | Single-Thread Throughput | σ | κ | Optimal Workers | Peak RPS | Instances for 20K |
|-----------|-------------------------|---|---|-----------------|----------|-------------------|
| Edge Gateway | 50,000 | 0.05 | 0.005 | 14 | 480K | 1 |
| Ingestion | 8,000 | 0.10 | 0.010 | 10 | 78K | 1 |
| **Risk Engine** | 2,500 | 0.15 | 0.020 | 7 | 17K | **2** |
| Ledger | 5,000 | 0.10 | 0.010 | 10 | 48K | 1 |
| Stream Processor | 10,000 | 0.08 | 0.008 | 11 | 110K | 1 |
| Batch Processor | 22,000 | 0.10 | 0.010 | 10 | 220K | 1 |

**Key Insight:** Risk Engine is the bottleneck — provision **2 instances** for the 20K RPS target.

---

## 4. Queueing Theory: M/M/c Model

### 4.1 Erlang C Formula

Beyond total concurrency, we need to know *queueing delay* — how long requests wait before being served. For an M/M/c queue (Poisson arrivals, exponential service, c servers):

**Erlang C** gives the probability that an arriving request must wait:

```
P(queue) = ErlangC(λ, μ, c)
```

Where:
- λ = arrival rate (req/sec)
- μ = service rate per worker (req/sec) = 1 / mean service time
- c = number of workers
- ρ = λ / (c × μ) = utilization (must be < 1 for stability)

### 4.2 Visual Model

![Little's Law Visual Model](../../diagrams/littles-law.svg)

### 4.3 Implementation

```csharp
public static class QueueingTheory
{
    // Erlang C formula for M/M/c queue
    public static double ErlangC(double lambda, double mu, int c)
    {
        var rho = lambda / (c * mu);
        if (rho >= 1) return double.PositiveInfinity; // Unstable

        var sum = Enumerable.Range(0, c)
            .Sum(k => Math.Pow(lambda / mu, k) / Factorial(k));
        var numerator = Math.Pow(lambda / mu, c) /
            (Factorial(c) * (1 - rho));
        return numerator / (sum + numerator);
    }

    public static double AvgQueueLength(double lambda, double mu, int c)
    {
        var cErlang = ErlangC(lambda, mu, c);
        var rho = lambda / (c * mu);
        return cErlang * rho / (1 - rho);
    }

    public static double AvgWaitTime(double lambda, double mu, int c)
    {
        return AvgQueueLength(lambda, mu, c) / lambda;
    }

    static double Factorial(int n) =>
        Enumerable.Range(1, n).Aggregate(1L, (a, b) => a * b);
}
```

### 4.4 Example: RiskEngine

| Parameter | Value |
|-----------|-------|
| λ (arrival) | 20,000 req/sec |
| μ (service per worker) | 250 req/sec (1 / 0.004s) |
| c (workers) | 10 |
| ρ (utilization) | 20,000 / (10 × 250) = 0.80 |
| P(queue) | 0.55 (55% of requests wait) |
| Avg wait | **1.1ms** |

**Interpretation:** At 80% utilization, over half of requests queue briefly. The 1.1ms average wait is acceptable within a 15ms budget, but pushing ρ above 0.85 causes wait times to grow non-linearly.

---

## 5. Auto-Scaling Based on Theory

### 5.1 HPA Configuration

```yaml
apiVersion: autoscaling/v2
kind: HorizontalPodAutoscaler
metadata:
  name: risk-engine-hpa
spec:
  scaleTargetRef:
    name: risk-engine
  minReplicas: 2
  maxReplicas: 16
  metrics:
  - type: Resource
    resource:
      name: cpu
      target:
        type: Utilization
        averageUtilization: 70  # ρ target — keep below 0.85
  - type: Pods
    pods:
      metric:
        name: http_requests_per_second
      target:
        type: AverageValue
        averageValue: "2500"  # μ per pod (2500 req/sec per pod)
  behavior:
    scaleUp:
      stabilizationWindowSeconds: 0
      policies:
      - type: Percent
        value: 100
        periodSeconds: 15
    scaleDown:
      stabilizationWindowSeconds: 300
      policies:
      - type: Percent
        value: 50
        periodSeconds: 15
```

### 5.2 KEDA for Event-Driven Scaling

For the StreamProcessor (Kafka consumer), use KEDA with Kafka lag:

```yaml
apiVersion: keda.sh/v1alpha1
kind: ScaledObject
metadata:
  name: stream-processor-keda
spec:
  scaleTargetRef:
    name: stream-processor
  minReplicaCount: 1
  maxReplicaCount: 10
  triggers:
  - type: kafka
    metadata:
      bootstrapServers: kafka:9092
      topic: clovis.transactions.validated
      consumerGroup: stream-processor
      lagThreshold: "100"
```

---

## 6. Trade-Off Analysis

| Approach | Pros | Cons | When to Use |
|----------|------|------|-------------|
| **Little's Law only** | Simple, exact for average concurrency | Doesn't predict queueing delay or saturation | Initial capacity sizing |
| **USL** | Predicts optimal worker count, retrograde point | Requires load test data to fit σ, κ | Worker pool sizing |
| **Erlang C** | Predicts queueing delay, wait times | Assumes exponential service times (approximation) | SLA-driven queueing analysis |
| **Empirical load testing** | Real-world validation | Expensive, environment-specific | Final validation before production |

---

## 7. Production Considerations

1. **Measure, don't guess:** Fit σ and κ from actual load tests, not assumptions.
2. **Headroom matters:** Always provision 2× the Little's Law concurrency to absorb burst variance.
3. **Watch ρ:** Keep utilization below 0.85. Above this, queueing delay grows exponentially.
4. **Monitor in production:** Track `clovis.resilience.circuit_breaker.state_changes`, `clovis.resilience.timeouts`, and queue depth as early warnings.
5. **Re-fit periodically:** Code changes, dependency upgrades, and traffic patterns shift σ and κ over time.

---

## 8. Further Reading

| Resource | Type | Relevance |
|----------|------|-----------|
| [Little's Law](https://en.wikipedia.org/wiki/Little%27s_law) — Wikipedia | Reference | Foundation of queueing theory |
| [Universal Scalability Law](http://www.perfdynamics.com/AllScales.html) — Neil Gunther | Reference | Scalability modeling |
| [Erlang C formula](https://en.wikipedia.org/wiki/Erlang_unit) — Wikipedia | Reference | M/M/c queueing |
| [Designing Data-Intensive Applications](https://dataintensive.net/) — Martin Kleppmann | Book | Distributed systems capacity |
| [The Practice of System and Network Administration](https://www.tsna.com/) — Limoncelli et al. | Book | Capacity planning practice |

---

## 9. Related Topics

- [Part 1: Project Setup & Monorepo Governance](../series-1-building-microservices/01-project-setup.md) — Solution structure and build conventions
- [Part 3: Generational GC / ZGC Equivalent — .NET GC Tuning](03-gc-tuning.md) — Server GC, `DOTNET_GCHeapHardLimit`, PGO
- [Part 4: ReadyToRun + PGO — .NET's AppCDS Equivalent](04-r2r-pgo.md) — Crossgen2, TieredPGO, Docker multi-stage
- [Series 1 Part 5: Two-Tier Near-Cache](../series-1-building-microservices/05-two-tier-cache.md) — MemoryCache + Redis + Pub/Sub invalidation
- [Series 2 Part 2: Latency Budgets](../series-2-fintech-architecture/02-latency-budgets.md) — 15ms P99 decomposition across the pipeline

---

## What's Next

[Part 3: Generational GC / ZGC Equivalent — .NET GC Tuning](03-gc-tuning.md) — Server GC, `DOTNET_GCHeapHardLimit`, PGO, and allocation optimization.