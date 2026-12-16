# 06 — Performance, Load & Chaos Testing Guide

## Testing Pyramid (5 Layers)

| Layer | Tool | Scope | CI |
|-------|------|-------|----|
| **1. Unit** | xUnit | Pure logic, domain, helpers | Every PR |
| **2. Integration** | xUnit + Testcontainers | DB, Redis, Kafka, HTTP | Every PR |
| **3. Contract** | Pact / OpenAPI | API compatibility | Nightly |
| **4. Load/Benchmark** | BenchmarkDotNet | Throughput, latency, allocations | Main branch |
| **5. Chaos** | Polly.Contrib.Simmy | Fault injection, resilience | Main branch |

## Running Tests

```bash
# Unit + Integration (no Docker)
dotnet test --configuration Release --filter "FullyQualifiedName!~Benchmarks"

# Architecture governance
dotnet test src/Tests/Clovis.ArchitectureTests --configuration Release

# Benchmarks (requires running services)
dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job ThroughputBenchmark
dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job LatencyBenchmark
dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job BatchBenchmark

# k6 Load Test (external)
docker run -i grafana/k6 run - < tests/k6/clovis-scale-and-chaos.js
```

## Benchmark Targets (from Java baseline)

| Benchmark | Target | Measurement |
|-----------|--------|-------------|
| **Throughput** | 21,186 – 23,500+ req/sec | `HighLoadLatencyBenchmark` |
| **P50 Latency** | ~0.6ms | `LatencyBenchmark` |
| **P95 Latency** | ~7.8ms | `LatencyBenchmark` |
| **P99 Latency** | ~13.6ms | `LatencyBenchmark` |
| **Batch Throughput** | 22,311 records/sec | `BatchBenchmark` |
| **EOD Reconciliation** | 139ms (50k items) | `BatchBenchmark` |

## Chaos Experiments

| Experiment | Fault | Expected Behavior |
|------------|-------|-------------------|
| **Risk Outage** | HTTP 503 from RiskEngine | CircuitBreaker opens, fallback to `ManualReviewRequired` |
| **Dependency Hang** | 400ms delay vs 25ms deadline | `StructuredTaskScope` cancels in ~28ms, no thread leak |
| **Redis Blackout** | Redis connection refused | L1 Caffeine serves reads, writes queue/degrade |
| **Poison Pill Flood** | 5,000 malformed Kafka events | All quarantined to `clovis.dlq`, valid events unaffected |

### Running Chaos Tests
```csharp
// Using Polly.Contrib.Simmy
var chaosPolicy = MonkeyPolicy.InjectFaultAsync(
    new HttpRequestException("Simulated outage"),
    injectionRate: 0.5); // 50% failure rate

await chaosPolicy.ExecuteAsync(() => httpClient.GetAsync("/api/v1/risk/evaluate"));
```

## Performance Profiling

### BenchmarkDotNet Diagnosers
```bash
# Memory allocations
dotnet run -c Release -- --job ThroughputBenchmark --memory

# GC behavior
dotnet run -c Release -- --job ThroughputBenchmark --gc

# Hardware counters (Linux perf)
dotnet run -c Release -- --job ThroughputBenchmark --hardwarecounters
```

### ETW / PerfView (Windows)
```bash
dotnet trace collect --process-id <pid> --providers Microsoft-DotNETCore-SampleProfiler
```

### Linux perf + Flamegraph
```bash
sudo perf record -g -p <pid> -- sleep 30
sudo perf script | ./flamegraph.pl > flame.svg
```

## k6 Load Test Script (`tests/k6/clovis-scale-and-chaos.js`)

```javascript
import http from 'k6/http';
import { check, sleep } from 'k6';

export const options = {
  scenarios: {
    ramp_up: {
      executor: 'ramping-arrival-rate',
      startRate: 100,
      timeUnit: '1m',
      preAllocatedVUs: 500,
      maxVUs: 2000,
      stages: [
        { target: 1000, duration: '2m' },
        { target: 5000, duration: '5m' },
        { target: 10000, duration: '10m' },
        { target: 0, duration: '2m' }
      ]
    }
  },
  thresholds: {
    'http_req_duration{type:checkout}': ['p(99)<15'],
    'http_req_failed': ['rate<0.01'],
    'checks': ['rate>0.99']
  }
};

export default function() {
  const payload = JSON.stringify({
    accountId: `acc-${__VU}-${__ITER}`,
    counterpartyId: 'merchant-1',
    amount: 99.99,
    currency: 'USD',
    region: 'US-EAST',
    deviceFingerprint: 'device-test'
  });

  const params = {
    headers: {
      'Content-Type': 'application/json',
      'X-Tenant-Id': 'tenant-load-test',
      'Idempotency-Key': `load-${__VU}-${__ITER}-${Date.now()}`
    },
    tags: { type: 'checkout' }
  };

  const res = http.post('http://edge-gateway:8080/api/v1/transactions', payload, params);
  
  check(res, {
    'status 202 or 200': (r) => r.status === 202 || r.status === 200,
    'latency < 15ms': (r) => r.timings.duration < 15
  });
  
  sleep(0.1);
}
```

## CI Integration (GitHub Actions)

```yaml
- name: Run benchmarks
  if: github.ref == 'refs/heads/main'
  run: |
    dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job ThroughputBenchmark
    dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job BatchBenchmark

- name: Upload benchmark results
  uses: actions/upload-artifact@v4
  with:
    name: benchmark-results
    path: '**/BenchmarkDotNet.Artifacts/**'
```

## Runbooks (Quick Reference)

| Alert | Runbook |
|-------|---------|
| **P99 > 15ms** | Check RateLimit, RiskEngine parallelism, DB connection pool |
| **Circuit Breaker Open** | Check downstream health, review timeout/deadline config |
| **Rate Limit 429 Spike** | Verify tenant quotas, check for noisy neighbor |
| **Kafka Lag Growing** | Scale StreamProcessor pods, check sink latency |
| **Batch Job Stuck** | Check partition checkpoint, DLQ for poison pills |
| **EOD Settlement Discrepancy** | Compare `tenant_settlements` vs `outbox_events`, re-reconcile |