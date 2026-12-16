---
title: "Part 3: Disaster Recovery — RPO=0, Backup/Restore, Cross-Region"
series: "Series 5: Advanced Topics & Production Hardening"
tags: [.net10, disaster-recovery, rpo, backup, restore, cross-region, outbox-replay]
date: 2026-07-09
---

## TL;DR

Achieve RPO=0 (zero data loss) and RTO<15min with outbox replay, settlement re-run, cross-region PostgreSQL replication, and automated failover.

## Disaster Recovery Targets

| Metric | Target | Implementation |
|--------|--------|----------------|
| **RPO (Recovery Point Objective)** | **0** (zero data loss) | Transactional outbox + synchronous replication |
| **RTO (Recovery Time Objective)** | **< 15 minutes** | Automated failover + pre-warmed DR cluster |
| **Backup Retention** | 30 days (incremental) | pgBackRest + WAL archiving |
| **Cross-Region Sync** | Synchronous (RPO=0) | PostgreSQL streaming replication |

## RPO=0: Transactional Outbox as Source of Truth

```
┌─────────────────────────────────────────────────────────────────┐
│                    RPO=0 ARCHITECTURE                            │
├─────────────────────────────────────────────────────────────────┤
│                                                                  │
│  1. Client Request                                               │
│         │                                                        │
│         ▼                                                        │
│  2. Single DB Transaction                                        │
│     ├── UPDATE account_balances                                  │
│     ├── INSERT ledger_entries                                    │
│     └── INSERT outbox_events  ← EVENT STAGED HERE (RPO=0)       │
│         │                                                        │
│         ▼                                                        │
│  3. Outbox Relay (Async, At-Least-Once)                         │
│     └── Kafka (acks=all, min.insync.replicas=2)                 │
│         │                                                        │
│         ▼                                                        │
│  4. Consumer Processing                                          │
│     ├── ClickHouse (Analytics)                                   │
│     ├── ScyllaDB (Telemetry)                                     │
│     └── Redis Invalidation                                       │
│                                                                  │
│  KEY INSIGHT: Outbox table = Source of Truth for DR             │
│  If Kafka/ClickHouse/ScyllaDB fail → Replay from Outbox         │
└─────────────────────────────────────────────────────────────────┘
```

## Outbox Replay for Recovery

```csharp
public sealed class OutboxReplayService
{
    private readonly OutboxDbContext _dbContext;
    private readonly IBus _bus;
    private readonly ILogger<OutboxReplayService> _logger;
    
    public async Task<ReplayResult> ReplayAsync(
        DateTimeOffset from, 
        DateTimeOffset to,
        string? tenantId = null,
        string? eventType = null,
        CancellationToken ct = default)
    {
        var query = _dbContext.OutboxEvents
            .Where(e => e.CreatedAt >= from && e.CreatedAt <= to
                     && e.PublishedAt != null);  // Only replay successfully published
        
        if (!string.IsNullOrEmpty(tenantId))
            query = query.Where(e => e.TenantId == tenantId);
        
        if (!string.IsNullOrEmpty(eventType))
            query = query.Where(e => e.EventType == eventType);
        
        var events = await query
            .OrderBy(e => e.CreatedAt)
            .ToListAsync(ct);
        
        var replayed = 0;
        var failed = 0;
        
        foreach (var e in events)
        {
            try
            {
                var msgType = Type.GetType(e.EventType);
                var msg = JsonSerializer.Deserialize(e.Payload, msgType);
                
                await _bus.Publish(msg, msgType, ctx => {
                    ctx.Headers.Set("replay", "true");
                    ctx.Headers.Set("originalPublishedAt", e.PublishedAt!.Value.ToString("O"));
                    ctx.Headers.Set("replayedAt", DateTimeOffset.UtcNow.ToString("O"));
                }, ct);
                
                replayed++;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to replay event {EventId}", e.Id);
                failed++;
            }
        }
        
        return new ReplayResult(replayed, failed, events.Count);
    }
    
    public async Task<ReplayResult> ReplayFailedEventsAsync(
        DateTimeOffset from, 
        DateTimeOffset to,
        CancellationToken ct = default)
    {
        // Replay events that failed during original processing
        var failedEvents = await _dbContext.DeadLetters
            .Where(d => d.FailedAt >= from && d.FailedAt <= to)
            .OrderBy(d => d.FailedAt)
            .ToListAsync(ct);
        
        var replayed = 0;
        var stillFailed = 0;
        
        foreach (var dlq in failedEvents)
        {
            try
            {
                var msgType = Type.GetType(dlq.EventType);
                var msg = JsonSerializer.Deserialize(dlq.Payload, msgType);
                
                await _bus.Publish(msg, msgType, ctx => {
                    ctx.Headers.Set("dlqReplay", "true");
                    ctx.Headers.Set("originalError", dlq.ErrorMessage);
                }, ct);
                
                // Remove from DLQ on success
                _dbContext.DeadLetters.Remove(dlq);
                replayed++;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to replay DLQ event {DlqId}", dlq.Id);
                stillFailed++;
            }
        }
        
        await _dbContext.SaveChangesAsync(ct);
        return new ReplayResult(replayed, stillFailed, failedEvents.Count);
    }
}

public sealed record ReplayResult(int Replayed, int Failed, int TotalAttempted);
```

## Settlement Re-run

```csharp
public sealed class SettlementReconciliationService
{
    public async Task<ReconciliationResult> ReRunSettlementAsync(
        DateOnly settlementDate, 
        string? tenantId = null,
        CancellationToken ct = default)
    {
        // 1. Get all validated transactions for date
        var transactions = await _dbContext.OutboxEvents
            .Where(e => e.EventType == "ValidatedTransactionEvent"
                     && e.CreatedAt >= settlementDate.ToDateTime(TimeOnly.MinValue)
                     && e.CreatedAt <= settlementDate.ToDateTime(TimeOnly.MaxValue)
                     && e.PublishedAt != null)
            .Select(e => JsonSerializer.Deserialize<ValidatedTransactionEvent>(e.Payload))
            .ToListAsync(ct);
        
        if (!string.IsNullOrEmpty(tenantId))
            transactions = transactions.Where(t => t.TenantId == tenantId).ToList();
        
        // 2. Group by tenant and calculate
        var settlements = transactions
            .GroupBy(t => t.TenantId)
            .Select(g => new TenantSettlement
            {
                SettlementId = Guid.NewGuid().ToString("N"),
                TenantId = g.Key,
                SettlementDate = settlementDate,
                TotalTransactions = g.Count(),
                TotalVolume = g.Sum(t => t.Amount),
                TotalFees = g.Sum(t => t.Amount * 0.005m), // 0.5% fee
                NetSettlementAmount = g.Sum(t => t.Amount) - g.Sum(t => t.Amount * 0.005m),
                ExpectedVolume = g.Sum(t => t.Amount), // Would come from external
                Status = "RECONCILED",
                ReconciledAt = DateTimeOffset.UtcNow
            })
            .ToList();
        
        // 3. Upsert settlements
        foreach (var s in settlements)
        {
            var existing = await _dbContext.TenantSettlements
                .FirstOrDefaultAsync(x => x.TenantId == s.TenantId && x.SettlementDate == settlementDate, ct);
            
            if (existing != null)
            {
                existing.TotalTransactions = s.TotalTransactions;
                existing.TotalVolume = s.TotalVolume;
                existing.TotalFees = s.TotalFees;
                existing.NetSettlementAmount = s.NetSettlementAmount;
                existing.Status = s.Status;
                existing.ReconciledAt = s.ReconciledAt;
            }
            else
            {
                _dbContext.TenantSettlements.Add(s);
            }
        }
        
        await _dbContext.SaveChangesAsync(ct);
        
        return new ReconciliationResult(settlements.Count, settlements.Sum(s => s.TotalTransactions));
    }
}
```

## Cross-Region PostgreSQL Replication

```yaml
# Primary (us-east-1) - pgBackRest config
[clovis-primary]
pg1-path=/var/lib/postgresql/17/main
pg1-port=5432
repo1-type=s3
repo1-s3-bucket=clovis-backups
repo1-s3-region=us-east-1
repo1-retention-full=30

# DR (us-west-2) - Streaming Replica
# postgresql.conf on DR:
# hot_standby = on
# max_standby_streaming_delay = 30s
# wal_receiver_status_interval = 10s
# primary_conninfo = 'host=primary.us-east-1.rds.amazonaws.com port=5432 
#   user=replicator password=*** application_name=dr_replica'
```

### Automated Failover

```bash
#!/bin/bash
# failover.sh - Automated DR failover (RTO < 15min)

set -euo pipefail

PRIMARY="primary.us-east-1.rds.amazonaws.com"
DR="dr.us-west-2.rds.amazonaws.com"
HEALTH_ENDPOINT="https://api.clovis.io/health"

echo "[$(date)] Checking primary health..."
if curl -sf "$HEALTH_ENDPOINT" > /dev/null; then
    echo "Primary healthy. No failover needed."
    exit 0
fi

echo "[$(date)] Primary unhealthy. Initiating failover..."

# 1. Promote DR replica
aws rds promote-read-replica --db-instance-identifier clovis-dr --region us-west-2

# 2. Wait for promotion
aws rds wait db-instance-available --db-instance-identifier clovis-dr --region us-west-2

# 2. Update DNS (Route53)
aws route53 change-resource-record-sets --hosted-zone-id Z123456789 \
  --change-batch '{
    "Changes": [{
      "Action": "UPSERT",
      "ResourceRecordSet": {
        "Name": "postgres.clovis.io",
        "Type": "CNAME",
        "TTL": 60,
        "ResourceRecords": [{"Value": "'$DR'"}]
      }
    }]
  }'

# 3. Update application config
kubectl patch configmap clovis-config -n clovis-system \
  -p '{"data":{"ConnectionStrings__PostgreSQL":"Host=dr.us-west-2.rds.amazonaws.com;Database=clovis;Username=postgres;Password=****"}}'

# 4. Restart services
kubectl rollout restart deployment -n clovis-system ingestion-service risk-engine ledger-service

# 5. Verify
sleep 30
if curl -sf "https://api.clovis.io/health"; then
    echo "[$(date)] Failover successful!"
    # Notify on-call
    curl -X POST "https://pagerduty.com/api/v1/events" -d '{"summary":"DR Failover Completed","severity":"info"}'
else
    echo "[$(date)] Failover verification failed!"
    exit 1
fi
```

## Backup Strategy

| Component | Tool | Frequency | Retention | RPO |
|-----------|------|-----------|-----------|-----|
| **PostgreSQL** | pgBackRest | Daily full + 5min WAL | 30 days | **0** |
| **Redis** | RDB + AOF | Hourly | 7 days | < 1hr |
| **Kafka** | MirrorMaker2 | Continuous | 7 days | **0** |
| **ClickHouse** | S3 backup | Daily | 90 days | < 24hr |
| **ScyllaDB** | nodetool snapshot + S3 | Daily | 30 days | < 24hr |

### pgBackRest Configuration

```ini
# /etc/pgbackrest/pgbackrest.conf
[clovis]
pg1-path=/var/lib/postgresql/17/main
pg1-port=5432

[global]
repo1-type=s3
repo1-s3-bucket=clovis-backups
repo1-s3-region=us-east-1
repo1-retention-full=30
repo1-retention-diff=7
repo1-retention-archive=30
compress-type=zst
compress-level=3
process-max=4
```

## DR Drill Automation

```bash
#!/bin/bash
# monthly-dr-drill.sh - Automated monthly DR drill

DRILL_START=$(date +%s)
DRILL_NAME="dr-drill-$(date +%Y%m%d)"

echo "=== Starting DR Drill: $DRILL_NAME ==="

# 1. Create isolated DR namespace
kubectl create namespace clovis-dr-drill --dry-run=client -o yaml | kubectl apply -f -

# 2. Restore PostgreSQL to drill cluster
pgbackrest --stanza=clovis --delta \
  --target-time="$(date -d '1 hour ago' --iso-8601=seconds)" \
  --db-include=clovis restore --db-path=/var/lib/postgresql/17/drill

# 3. Restore Redis from RDB
redis-cli -h dr-redis BGREWRITEAOF

# 4. Deploy services to drill namespace
kubectl apply -k k8s/overlays/dr-drill

# 5. Wait for readiness
kubectl wait --for=condition=ready pod -l app=ingestion-service -n clovis-dr-drill --timeout=300s

# 6. Run smoke test
RESPONSE=$(curl -s -w "%{http_code}" -X POST "http://dr-ingestion.clovis-dr-drill.svc.cluster.local:8081/api/v1/transactions" \
  -H "Content-Type: application/json" \
  -H "X-Tenant-Id: dr-drill" \
  -d '{"accountId":"acc-1","counterpartyId":"merch-1","amount":100,"currency":"USD","region":"US","deviceFingerprint":"drill"}')

# 7. Verify response
if [[ $RESPONSE == *"202"* ]]; then
    echo "✓ Smoke test passed"
else
    echo "✗ Smoke test failed: $RESPONSE"
    exit 1
fi

# 8. Cleanup
kubectl delete namespace clovis-dr-drill

DRILL_END=$(date +%s)
DURATION=$((DRILL_END - DRILL_START))

echo "=== DR Drill Completed in ${DURATION}s ==="
echo "RTO: ${DURATION}s (Target: < 900s)"

# Record metrics
curl -X POST "http://prometheus:9090/api/v1/import" -d "dr_drill_duration_seconds $DURATION"
```

## What's Next

[Part 4: Security Hardening — mTLS, Secrets Rotation, Audit Logging](series-5-production-hardening/04-security-hardening.md) — Certificate management, Vault integration, and audit logging.