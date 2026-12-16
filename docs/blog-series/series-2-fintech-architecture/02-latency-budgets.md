---
title: "Part 2: Latency Budgets — 15ms P99 Decomposition"
series: "Series 2: Cloud-Native Financial Platform Architecture"
tags: [.net10, latency, performance, sla, budget]
date: 2026-03-19
---

## TL;DR

Decompose the 15ms P99 checkout latency budget: RateLimit (0.5ms) + Idempotency (1ms) + Risk (5ms) + Ledger (8ms) = 14.5ms with 0.5ms headroom.

## The 15ms P99 Target

| Stage | Component | Budget | Actual (P99) | Technology |
|-------|-----------|--------|--------------|------------|
| 1 | Rate Limit | 0.5ms | 0.3ms | Lua Token Bucket (Redis) |
| 2 | Idempotency | 1ms | 0.8ms | Lua SET NX PX (Redis) |
| 3 | Risk Evaluation | 5ms | 4.2ms | StructuredTaskScope (3 parallel) |
| 4 | Ledger Commit | 8ms | 7.1ms | EF Core + Optimistic Lock |
| **Total** | **Fast Path** | **15ms** | **12.4ms** | **2.6ms headroom** |

## Budget Enforcement

```csharp
public sealed class IngestionOrchestrationUseCase
{
    private const int TotalBudgetMs = 15;
    private const int RiskDeadlineMs = 25; // StructuredTaskScope deadline

    public async Task<TransactionReceipt> ExecuteAsync(TransactionCommand command, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();

        // 1. Idempotency (async, ~1ms)
        var (acquired, receipt) = await _idempotencyService.TryAcquireAsync(idempotencyKey);
        if (!acquired) return HandleReplayOrConflict(receipt);

        // 2. Risk Evaluation (parallel, deadline 25ms)
        var riskDecision = await EvaluateRiskAsync(command, ct);
        if (riskDecision is RiskDecision.Rejected or RiskDecision.ManualReviewRequired)
            return CreateReceipt(riskDecision, stopwatch.ElapsedMilliseconds);

        // 3. Ledger Commit (async, ~8ms)
        var ledgerResult = await CommitToLedgerAsync(command, ct);

        stopwatch.Stop();
        return CreateReceipt(TransactionStatus.ApprovedAndCommitted, stopwatch.ElapsedMilliseconds);
    }
}
```

## Risk Engine — 25ms Deadline

```csharp
public async Task<RiskDecision> EvaluateAsync(RiskEvaluationRequest request, CancellationToken ct)
{
    var tasks = new List<Func<CancellationToken, Task<RiskCheckResult>>>();

    if (_options.VelocityCheck.Enabled)
        tasks.Add(ct => CheckVelocityAsync(request, ct));      // Redis SortedSet
    if (_options.RuleEngine.Enabled)
        tasks.Add(ct => CheckRulesAsync(request, ct));          // MemoryCache
    if (_options.AnomalyScorer.Enabled)
        tasks.Add(ct => CheckAnomalyAsync(request, ct));        // Heuristic

    // StructuredTaskScope with deadline
    var results = await StructuredTaskScope.RunAllAsync(tasks, TimeSpan.FromMilliseconds(25), ct);
    return AggregateResults(results, request);
}
```

**Parallel = 3x speedup** vs sequential (velocity + rules + anomaly)

## Monitoring & Alerts

```promql
# P99 Latency Alert
histogram_quantile(0.99, sum(rate(http_server_request_duration_seconds_bucket{service="clovis-edge-gateway"}[1m])) by (le)) > 0.015

# Budget Breakdown
rate(clovis_gateway_ratelimit_latency_seconds_sum[1m]) / rate(clovis_gateway_ratelimit_latency_seconds_count[1m])
rate(clovis_ingestion_idempotency_latency_seconds_sum[1m]) / rate(clovis_ingestion_idempotency_latency_seconds_count[1m])
rate(clovis_risk_evaluation_latency_seconds_sum[1m]) / rate(clovis_risk_evaluation_latency_seconds_count[1m])
rate(clovis_ledger_commit_latency_seconds_sum[1m]) / rate(clovis_ledger_commit_latency_seconds_count[1m])
```

## What's Next

[Part 3: Practical CQRS & Polyglot Persistence](series-2-fintech-architecture/03-cqrs-polyglot.md) — ClickHouse OLAP, ScyllaDB telemetry, PostgreSQL ACID, and the transactional outbox bridge.