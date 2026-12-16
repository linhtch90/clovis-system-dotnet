---
title: "Part 2: Multi-Tenant Isolation — Rate Limits, Resource Quotas, Noisy Neighbor"
series: "Series 5: Advanced Topics & Production Hardening"
tags: [.net10, multi-tenancy, isolation, rate-limiting, quotas, noisy-neighbor, kubernetes]
date: 2026-07-02
---

## TL;DR

Implement bulletproof multi-tenant isolation: per-tenant rate limits, resource quotas, noisy neighbor protection, and Kubernetes namespace isolation.

## Multi-Tenancy Architecture

```
┌─────────────────────────────────────────────────────────────────┐
│                    TENANT ISOLATION LAYERS                       │
├─────────────────────────────────────────────────────────────────┤
│  Layer 1: Network          │ Kubernetes NetworkPolicy           │
│  Layer 2: Compute          │ K8s Resource Quotas + LimitRanges  │
│  Layer 3: Rate Limiting    │ Per-tenant Lua Token Bucket        │
│  Layer 4: Data             │ Row-level security (RLS)           │
│  Layer 5: Observability    │ Tenant-scoped metrics/logs         │
└─────────────────────────────────────────────────────────────────┘
```

## Layer 1: Network Isolation

```yaml
# NetworkPolicy per tenant
apiVersion: networking.k8s.io/v1
kind: NetworkPolicy
metadata:
  name: tenant-acme-isolation
  namespace: clovis-system
spec:
  podSelector:
    matchLabels:
      tenant: acme
  policyTypes:
  - Ingress
  - Egress
  ingress:
  - from:
    - namespaceSelector:
        matchLabels:
          name: ingress-nginx
    - podSelector:
        matchLabels:
          app: edge-gateway
  egress:
  - to:
    - podSelector:
        matchLabels:
          app: ingestion-service
    - podSelector:
        matchLabels:
          app: risk-engine
    - podSelector:
        matchLabels:
          app: ledger-service
```

## Layer 2: Compute Quotas

```yaml
# ResourceQuota per tenant namespace
apiVersion: v1
kind: ResourceQuota
metadata:
  name: tenant-acme-quota
  namespace: tenant-acme
spec:
  hard:
    requests.cpu: "4"
    requests.memory: 8Gi
    limits.cpu: "8"
    limits.memory: 16Gi
    pods: "20"
    services: "10"
    persistentvolumeclaims: "5"

---
# LimitRange for default container limits
apiVersion: v1
kind: LimitRange
metadata:
  name: tenant-acme-limits
  namespace: tenant-acme
spec:
  limits:
  - default:
      cpu: "500m"
      memory: "1Gi"
    defaultRequest:
      cpu: "100m"
      memory: "256Mi"
    type: Container
```

## Layer 3: Per-Tenant Rate Limiting

```csharp
public sealed class RedisTokenBucketRateLimiter
{
    private readonly LuaScript _tokenBucketScript = LuaScript.Prepare(@"
        local key = KEYS[1]
        local capacity = tonumber(ARGV[1])
        local refillRate = tonumber(ARGV[2])
        local now = tonumber(ARGV[3])
        local requested = tonumber(ARGV[4])
        local ttl = tonumber(ARGV[5])

        local bucket = redis.call('HMGET', key, 'tokens', 'lastRefill')
        local tokens = tonumber(bucket[1])
        local lastRefill = tonumber(bucket[2])

        if tokens == nil then
            tokens = capacity
            lastRefill = now
        end

        local elapsed = now - lastRefill
        local refill = elapsed * refillRate
        tokens = math.min(capacity, tokens + refill)

        local allowed = 0
        local remaining = tokens
        local retryAfter = 0

        if tokens >= requested then
            tokens = tokens - requested
            allowed = 1
            remaining = tokens
        else
            allowed = 0
            remaining = tokens
            retryAfter = math.ceil((requested - tokens) / refillRate)
            if retryAfter < 1 then retryAfter = 1 end
        end

        redis.call('HMSET', key, 'tokens', tokens, 'lastRefill', now)
        redis.call('EXPIRE', key, ttl)

        return {allowed, remaining, retryAfter}
    ");

    public async Task<RateLimitResult> TryConsumeAsync(
        string tenantId, 
        TenantRateLimitConfig config,
        int tokens = 1,
        CancellationToken ct = default)
    {
        var key = $"ratelimit:{tenantId}";
        var capacity = config.PermitLimit;
        var refillRate = (double)capacity / config.Window.TotalSeconds;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ttl = (int)config.Window.TotalSeconds + 60;

        var result = await _database.ScriptEvaluateAsync(_tokenBucketScript, new
        {
            key = (RedisKey)key,
            capacity = capacity,
            refillRate = refillRate,
            now = now,
            requested = tokens,
            ttl = ttl
        });

        var values = (RedisResult[])result!;
        return new RateLimitResult((bool)values[0], (long)values[1], (long)values[2]);
    }
}
```

**Per-Tenant Configuration:**

```json
{
  "TenantRateLimits": {
    "acme": {
      "permitLimit": 10000,
      "window": "00:01:00",
      "burstAllowance": 1.5
    },
    "enterprise-corp": {
      "permitLimit": 100000,
      "window": "00:01:00",
      "burstAllowance": 2.0
    },
    "startup-io": {
      "permitLimit": 1000,
      "window": "00:01:00",
      "burstAllowance": 1.0
    }
  }
}
```

## Layer 4: Row-Level Security (PostgreSQL)

```sql
-- Enable RLS on shared tables
ALTER TABLE account_balances ENABLE ROW LEVEL SECURITY;
ALTER TABLE ledger_entries ENABLE ROW LEVEL SECURITY;
ALTER TABLE outbox_events ENABLE ROW LEVEL SECURITY;

-- Policy: tenant can only see their data
CREATE POLICY tenant_isolation ON account_balances
    USING (tenant_id = current_setting('app.current_tenant_id'));

CREATE POLICY tenant_isolation ON ledger_entries
    USING (tenant_id = current_setting('app.current_tenant_id'));

-- Set tenant context per request
-- In LedgerService:
await _dbContext.Database.ExecuteSqlRawAsync(
    "SET LOCAL app.current_tenant_id = {0}", tenantId);
```

## Layer 5: Tenant-Scoped Observability

```csharp
// Metrics with tenant labels
var requestCounter = _meter.CreateCounter<long>(
    "clovis.requests.total",
    description: "Total requests by tenant");

public async Task<ActionResult<TransactionReceipt>> Submit(TransactionCommand cmd)
{
    var tenantId = RequestContextHolder.Current.TenantId;
    
    _requestCounter.Add(1, 
        new KeyValuePair<string, object?>("tenant", tenantId),
        new KeyValuePair<string, object?>("endpoint", "transactions"));
    
    // ... processing
}
```

**Grafana Dashboard per Tenant:**
```json
{
  "dashboard": {
    "title": "Tenant {{var-tenant}} - Clovis Metrics",
    "templating": {
      "list": [
        {
          "name": "tenant",
          "type": "query",
          "query": "label_values(clovis_requests_total, tenant)",
          "refresh": 1
        }
      ]
    },
    "panels": [
      {
        "title": "RPS",
        "targets": [{
          "expr": "sum(rate(clovis_requests_total{tenant=\"$tenant\"}[1m]))"
        }]
      },
      {
        "title": "P99 Latency",
        "targets": [{
          "expr": "histogram_quantile(0.99, sum(rate(http_server_request_duration_seconds_bucket{tenant=\"$tenant\"}[1m])) by (le))"
        }]
      }
    ]
  }
}
```

## Noisy Neighbor Protection

### Detection

```csharp
public sealed class NoisyNeighborDetector : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            // Check for tenants exceeding quota
            var violations = await _metricsClient.QueryAsync(@"
                sum by (tenant) (rate(clovis_ratelimit_rejected_total[5m])) > 100
            ");
            
            foreach (var tenant in violations)
            {
                await _alertService.SendAsync(new Alert
                {
                    Severity = AlertSeverity.Warning,
                    Title = "Noisy Neighbor Detected",
                    Description = $"Tenant {tenant} exceeding rate limit quota",
                    Labels = { ["tenant"] = tenant }
                });
                
                // Auto-throttle: reduce tenant's limit by 50%
                await _rateLimitConfigService.ReduceLimitAsync(tenant, 0.5);
            }
            
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
```

### Mitigation

```yaml
# KEDA Scaler with tenant-aware scaling
apiVersion: keda.sh/v1alpha1
kind: ScaledObject
metadata:
  name: ingestion-service-scaler
spec:
  scaleTargetRef:
    name: ingestion-service
  pollingInterval: 15
  cooldownPeriod: 180
  minReplicaCount: 3
  maxReplicaCount: 50
  triggers:
  - type: prometheus
    metadata:
      serverAddress: http://prometheus:9090
      metricName: http_requests_per_second
      query: |
        sum by (tenant) (rate(http_server_requests_seconds_count{service="ingestion"}[1m]))
      threshold: "500"
      authModes: "none"
  # Per-tenant fallback
  fallback:
    failureThreshold: 3
    replicas: 10
```

## What's Next

[Part 3: Disaster Recovery — RPO=0, Backup/Restore, Cross-Region](series-5-production-hardening/03-disaster-recovery.md) — Outbox replay, settlement re-run, cross-region failover.