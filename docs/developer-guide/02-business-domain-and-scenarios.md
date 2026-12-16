# 02 — Business Domain, Invariants & Scenarios

## Domain Model: Multi-Tenant B2B2C Financial Platform

### Core Entities
| Entity | Description | Key Attributes |
|--------|-------------|----------------|
| **Tenant** | Merchant/organization using the platform | `tenantId`, `name`, `tier`, `rateLimitConfig` |
| **Account** | Customer or merchant financial account | `accountId`, `tenantId`, `currency`, `balance` |
| **Transaction** | Financial movement between accounts | `transactionId`, `accountId`, `counterpartyId`, `amount`, `currency`, `status` |
| **LedgerEntry** | Immutable audit record | `entryId`, `transactionId`, `accountId`, `amount`, `type`, `balanceAfter` |
| **Settlement** | End-of-day reconciliation | `settlementId`, `tenantId`, `date`, `totalVolume`, `fees`, `netAmount` |

### Ubiquitous Language
- **Idempotency Key**: Client-generated unique key for retry deduplication
- **Correlation ID**: Request trace identifier propagated across services
- **Risk Decision**: `Approved` | `ManualReviewRequired` | `Rejected`
- **Settlement Date**: Business date for EOD reconciliation (UTC midnight cutoff)

---

## Four Non-Negotiable Financial Invariants

| # | Invariant | Enforcement Mechanism |
|---|-----------|----------------------|
| **1** | **Zero Double-Charge** — Same `IdempotencyKey` never commits twice | Atomic Redis Lua `SET NX PX` at Edge Gateway + Ingestion Service |
| **2** | **Zero Data Loss (RPO=0)** — Every committed transaction reaches Kafka | Transactional Outbox (`FOR UPDATE SKIP LOCKED`) + `acks=all` |
| **3** | **ACID Balance Integrity** — No phantom/overdraft balances | PostgreSQL `@Version` optimistic locking + single transaction |
| **4** | **Sub-15ms P99 Fast Path** — Checkout latency budget | Lua rate limit, parallel risk, async outbox, Near-Cache |

---

## Five End-to-End Scenarios

### 1. Happy Path Checkout (`<15ms P99`)
```
Client → EdgeGateway (rate limit) → Ingestion (idempotency) 
  → RiskEngine (parallel: velocity+rules+anomaly) 
  → LedgerService (debit+credit+outbox) → 202 Accepted
```
**Latency Budget**: RateLimit(0.5ms) + Idempotency(1ms) + Risk(5ms) + Ledger(8ms) = **~14.5ms P99**

### 2. Idempotent Replay (`<1ms`)
```
Client (retry) → EdgeGateway → Ingestion → RedisIdempotency (found receipt) → 200 OK (replay)
```

### 3. Risk Rejection (`422`)
```
RiskEngine → Rejected/ManualReview → Ingestion → 422 UnprocessableEntity (no ledger touch)
```

### 4. EOD Settlement (`00:15 UTC`)
```
Hangfire Cron → BatchProcessor (partitioned) 
  → Calculate per-tenant totals from outbox 
  → Reconcile vs expected → TenantSettlement → 22,000+ rec/sec
```

### 5. Stream Processing (Sub-second Freshness)
```
Ledger outbox → Kafka → StreamProcessor (micro-batch 100) 
  → Parallel: ClickHouse (OLAP) + ScyllaDB (telemetry) + Redis (invalidation)
```

---

## Error Code Contract (RFC 9457 ProblemDetails)

| HTTP | Type | Title | When |
|------|------|-------|------|
| 400 | `https://tools.ietf.org/html/rfc9110#section-15.5.1` | Invalid Request | Validation failure |
| 401 | `https://tools.ietf.org/html/rfc9110#section-15.5.2` | Unauthorized | Missing auth |
| 409 | `https://clovis.io/errors/duplicate-in-flight` | Duplicate In-Flight | Same `IdempotencyKey` processing |
| 409 | `https://clovis.io/errors/concurrency-conflict` | Concurrency Conflict | `@Version` mismatch |
| 409 | `https://clovis.io/errors/insufficient-funds` | Insufficient Funds | Balance < amount |
| 422 | `https://clovis.io/errors/risk-rejected` | Risk Rejected | RiskEngine rejects |
| 429 | `https://tools.ietf.org/html/rfc9110#section-15.5.4` | Too Many Requests | Rate limit exceeded |
| 500 | `https://tools.ietf.org/html/rfc9110#section-15.6.1` | Internal Error | Unexpected failure |
| 503 | `https://tools.ietf.org/html/rfc9110#section-15.6.4` | Service Unavailable | Circuit breaker open |

All responses include: `correlationId`, `tenantId`, `traceId`, `instance`