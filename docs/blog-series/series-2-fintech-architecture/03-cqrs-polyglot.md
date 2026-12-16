---
title: "Part 3: Practical CQRS & Polyglot Persistence"
series: "Series 2: Cloud-Native Financial Platform Architecture"
tags: [.net10, cqrs, clickhouse, scylladb, postgresql, polyglot]
date: 2026-03-26
---

## TL;DR

Implement CQRS with polyglot persistence: PostgreSQL for ACID ledger, ClickHouse for OLAP analytics, ScyllaDB for time-series telemetry — all synchronized via transactional outbox.

## Three Data Models

| Model | Database | Purpose | Consistency |
|-------|----------|---------|-------------|
| **Command** | PostgreSQL | ACID ledger, balances | Strong (RPO=0) |
| **Analytics (OLAP)** | ClickHouse | Quantiles, aggregations, dashboards | Eventual (sub-sec) |
| **Telemetry** | ScyllaDB | Daily time-series, drill-down | Eventual (sub-sec) |

## Write Path — Single Source of Truth

```
LedgerService (PostgreSQL)
    │
    ├─▶ UPDATE account_balances (optimistic lock)
    ├─▶ INSERT ledger_entries (immutable)
    └─▶ INSERT outbox_events (ValidatedTransactionEvent)
            │
            ▼
    Outbox Relay (MassTransit)
            │
            ▼
    Kafka: clovis.transactions.validated
            │
     ┌──────┴──────┐
     ▼             ▼
┌─────────┐   ┌─────────┐
│ClickHouse│   │ScyllaDB │
│(OLAP)    │   │(Time-sr)│
└─────────┘   └─────────┘
```

## ClickHouse — OLAP Analytics

```sql
-- Table: validated_transactions
CREATE TABLE clovis.validated_transactions
(
    event_id String,
    transaction_id String,
    account_id String,
    counterparty_id String,
    amount Decimal64(4),
    currency String,
    region String,
    risk_score Float64,
    risk_decision String,
    occurred_at DateTime64(3),
    tenant_id String
) ENGINE = MergeTree()
PARTITION BY toYYYYMM(occurred_at)
ORDER BY (tenant_id, occurred_at)
TTL occurred_at + INTERVAL 2 YEAR;
```

**Quantile Query (P99 Risk Score):**
```sql
SELECT
    tenant_id,
    count() as total_transactions,
    sum(amount) as total_volume,
    avg(risk_score) as avg_risk_score,
    quantile(0.99)(risk_score) as p99_risk_score,
    countIf(risk_score > 0.7) as high_risk_count
FROM clovis.validated_transactions
WHERE tenant_id = {tenantId:String}
  AND occurred_at >= {windowStart:DateTime64(3)}
  AND occurred_at <= {windowEnd:DateTime64(3)}
GROUP BY tenant_id
FORMAT JSONEachRow;
```

**HTTP Bulk Insert (JSONEachRow):**
```csharp
var json = events.Select(e => JsonSerializer.Serialize(new {
    event_id = e.EventId,
    transaction_id = e.TransactionId,
    // ...
})).Aggregate((a, b) => a + "\n" + b);

await _httpClient.PostAsync(
    $"{_options.ConnectionString}/?query=INSERT+INTO+clovis.validated_transactions+FORMAT+JSONEachRow",
    new StringContent(json, Encoding.UTF8, "application/json"));
```

## ScyllaDB — Time-Series Telemetry

```sql
-- Table: telemetry_by_tenant_day
CREATE TABLE clovis.telemetry_by_tenant_day (
    tenant_id text,
    bucket_day date,
    occurred_at timestamp,
    event_id text,
    transaction_id text,
    account_id text,
    counterparty_id text,
    amount decimal,
    currency text,
    region text,
    risk_score double,
    risk_decision text,
    PRIMARY KEY ((tenant_id, bucket_day), occurred_at)
) WITH CLUSTERING ORDER BY (occurred_at DESC)
  AND compaction = {'class': 'TimeWindowCompactionStrategy'}
  AND default_time_to_live = 2592000; -- 30 days
```

**UNLOGGED BATCH for High Throughput:**
```csharp
var batch = new BatchStatement();
foreach (var e in events)
{
    batch.Add(_insertStatement.Bind(
        e.TenantId, e.OccurredAt.Date, e.OccurredAt.UtcDateTime,
        e.EventId, e.TransactionId, e.AccountId, e.CounterpartyId,
        e.Amount, e.Currency, e.Region, e.RiskScore, e.RiskDecision));
}
await _session.ExecuteAsync(batch); // UNLOGGED = no WAL, 10x faster
```

## Read Path — CQRS Query Service

```csharp
public sealed class AnalyticsQueryService
{
    public async Task<AnalyticsSummaryDto?> GetTenantSummaryAsync(string tenantId, DateTimeOffset? start, DateTimeOffset? end, CancellationToken ct)
    {
        var cacheKey = $"summary:{tenantId}:{start:yyyyMMddHH}:{end:yyyyMMddHH}";
        return await _summaryCache.GetOrAddAsync(cacheKey,
            _ => _clickHouseClient.GetTenantSummaryAsync(tenantId, start ?? DateTimeOffset.UtcNow.AddHours(-1), end ?? DateTimeOffset.UtcNow, ct),
            TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1), ct);
    }

    public async Task<IReadOnlyList<TelemetryEventDto>> GetTelemetryAsync(string tenantId, DateOnly bucketDay, int limit, CancellationToken ct)
    {
        var cacheKey = $"telemetry:{tenantId}:{bucketDay:yyyyMMdd}:{limit}";
        return await _telemetryCache.GetOrAddAsync(cacheKey,
            _ => _scyllaClient.GetTelemetryAsync(tenantId, bucketDay, limit, ct),
            TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), ct);
    }
}
```

**Two-Tier Cache Invalidation:**
```csharp
// StreamProcessor after sink writes
await _redisInvalidation.InvalidateAsync(events.Select(e => $"account:{e.AccountId}").Distinct());
```

## What's Next

[Part 4: Distributed Reliability Without 2PC](series-2-fintech-architecture/04-distributed-reliability.md) — Transactional outbox, saga orchestration, eventual consistency, and idempotent consumers.