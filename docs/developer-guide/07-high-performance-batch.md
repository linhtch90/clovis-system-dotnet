# 07 — High-Performance Batch Processing

## Spring Batch 6 → .NET 10 Mapping

| Spring Batch 6 | .NET 10 Equivalent |
|----------------|-------------------|
| `Job` / `Step` | `BatchJobOrchestrationService` + partition tasks |
| `Partitioner` | `BucketRangePartitioner` |
| `ItemReader<T>` | `KeysetStagingItemReader<T>` |
| `ItemProcessor<T>` | `BulkTransactionItemProcessor` |
| `ItemWriter<T>` | `BatchItemWriter` |
| `ExecutionContext` | `CheckpointState` (JSON in partition execution) |
| `JobRepository` | `BatchDbContext` (EF Core) |
| `JobLauncher` | `BatchController` + Hangfire |
| `Chunk` | `ChunkSize` (1000 default) |
| `SkipListener` | DLQ with `REQUIRES_NEW` transaction |
| `StepExecutionListener` | Partition execution status updates |

---

## Partitioning Strategy

### BucketRangePartitioner
```csharp
// Divides [minSeq, maxSeq] into N equal ranges
var itemsPerPartition = (maxSeq - minSeq + 1) / partitionCount;

for (int i = 0; i < partitionCount; i++) {
    var startSeq = minSeq + i * itemsPerPartition;
    var endSeq = (i == partitionCount - 1) ? maxSeq : startSeq + itemsPerPartition - 1;
}
```

**Why Sequence-Based?**
- O(1) range queries (`WHERE item_seq BETWEEN @start AND @end`)
- No `OFFSET/LIMIT` performance degradation
- Natural ordering preserved
- Easy restart (resume from last sequence)

---

## Keyset Seek Pagination (O(1))

### Java Equivalent
```java
// Spring Batch Keyset Staging Item Reader
SELECT * FROM batch_staging_items 
WHERE item_seq > :lastSeq 
ORDER BY item_seq 
LIMIT :chunkSize
```

### .NET Implementation
```csharp
public async Task<IReadOnlyList<T>> ReadChunkAsync(CancellationToken ct)
{
    var nextSeq = _currentSequence + 1;
    var endSeq = Math.Min(nextSeq + _chunkSize - 1, _partition.EndSequence);

    var items = await _dbContext.StagingItems
        .Where(i => i.ItemSeq >= nextSeq && i.ItemSeq <= endSeq && i.Status == "PENDING")
        .OrderBy(i => i.ItemSeq)
        .Select(i => new { i.ItemSeq, i.Payload })
        .ToListAsync(ct);
    // ...
}
```

**Performance:** Constant time regardless of table size (index seek on `item_seq`).

---

## Checkpoint & Restart

### Checkpoint State
```csharp
public sealed record CheckpointState(
    long LastSequence,
    bool Exhausted,
    string PartitionKey)
{
    public string ToJson() => JsonSerializer.Serialize(this);
}
```

### Persistence
```csharp
// After each chunk
await _dbContext.PartitionExecutions
    .Where(p => p.ExecutionId == partition.ExecutionId && p.PartitionIndex == partition.PartitionIndex)
    .ExecuteUpdateAsync(p => p
        .SetProperty(x => x.CheckpointData, checkpoint.ToJson())
        .SetProperty(x => x.UpdatedAt, DateTimeOffset.UtcNow), ct);
```

### Restart Logic
```csharp
// On job restart, restore checkpoint
var checkpoint = CheckpointState.FromJson(partitionExecution.CheckpointData);
reader.RestoreCheckpoint(checkpoint);
```

---

## DLQ Isolation (REQUIRES_NEW)

### Problem
Failed items must not block successful items or roll back the chunk transaction.

### Solution: Separate Transaction for DLQ
```csharp
private async Task WriteToDeadLetterAsync(string executionId, BulkTransactionItem item, string error, CancellationToken ct)
{
    var deadLetter = new BatchDeadLetter { ... };
    
    // New connection = new transaction (REQUIRES_NEW)
    await using var dlqConnection = _dbContext.Database.GetDbConnection();
    if (dlqConnection.State != ConnectionState.Open)
        await dlqConnection.OpenAsync(ct);
    
    await using var dlqTransaction = await dlqConnection.BeginTransactionAsync(ct);
    try {
        var cmd = dlqConnection.CreateCommand();
        cmd.Transaction = dlqTransaction;
        cmd.CommandText = "INSERT INTO batch_dead_letters ...";
        // ... parameters
        await cmd.ExecuteNonQueryAsync(ct);
        await dlqTransaction.CommitAsync(ct);
    } catch {
        await dlqTransaction.RollbackAsync(ct);
        throw;
    }
}
```

---

## EOD Settlement Reconciliation

### Job Flow

![EOD Settlement Reconciliation — Job Flow](../../diagrams/eod-settlement-job-flow.svg)

The EOD settlement job follows this flow:

1. **Hangfire Cron** triggers at 00:15 UTC
2. **BatchController** launches the `dailySettlementReconciliationJob`
3. **BatchJobOrchestrationService** orchestrates the job
4. **Get Tenants** — retrieves tenants with transactions on the settlement date
5. **Parallel Processing** — semaphore-limited (max 4) concurrent partition processing
   - Calculate totals from outbox_events
   - Compare vs expected (external source)
   - Compute discrepancy
   - Persist TenantSettlement
6. **Aggregate Results** → JobExecutionDto

### Settlement Entity
```csharp
public sealed record TenantSettlementSummaryDto(
    string TenantId,
    DateOnly SettlementDate,
    long TotalTransactions,
    decimal TotalVolume,
    decimal TotalFees,
    decimal NetSettlementAmount,
    DateTimeOffset ReconciledAt,
    SettlementStatus Status); // Pending, Reconciling, Reconciled, Discrepancy, Failed
```

### Discrepancy Handling
```csharp
settlement.Discrepancy = settlement.ExpectedVolume - settlement.NetSettlementAmount;

if (Math.Abs(settlement.Discrepancy) > _options.Jobs.EodSettlement.ToleranceThreshold)
{
    settlement.Status = "DISCREPANCY";
    // Alert ops team
}
```

---

## Hangfire Integration

### Configuration
```csharp
services.AddHangfire(config => 
    config.UsePostgreSqlStorage(connectionString));

services.AddHangfireServer(options =>
    options.WorkerCount = Environment.ProcessorCount);
```

### Recurring Jobs
```csharp
// EOD Settlement at 00:15 UTC
RecurringJob.AddOrUpdate<IEodSettlementJob>(
    "eod-settlement",
    job => job.ExecuteAsync(CancellationToken.None),
    "15 0 * * *");

// Outbox Housekeeping daily at 02:00
RecurringJob.AddOrUpdate<IHousekeepingJob>(
    "outbox-housekeeping",
    job => job.ExecuteAsync(CancellationToken.None),
    "0 2 * * *");
```

### Dashboard
```csharp
app.UseHangfireDashboard("/hangfire", new DashboardOptions
{
    Authorization = [new HangfireAuthorizationFilter()] // Require admin
});
```

---

## KEDA Autoscaling for Batch

### ScaledObject for Partition Scaling
```yaml
apiVersion: keda.sh/v1alpha1
kind: ScaledObject
metadata:
  name: batch-processor-scaler
spec:
  scaleTargetRef:
    name: batch-processor
  pollingInterval: 30
  cooldownPeriod: 300
  minReplicaCount: 1
  maxReplicaCount: 16
  triggers:
    - type: prometheus
      metadata:
        serverAddress: http://prometheus:9090
        metricName: clovis_batch_pending_items
        query: sum(clovis_batch_pending_items)
        threshold: "10000"
    - type: cpu
      metadata:
        type: Utilization
        value: "70"
```

---

## Benchmarks & Targets

| Metric | Target | Measurement |
|--------|--------|-------------|
| **Bulk Ingestion** | 22,311 records/sec | 50K items, 8 partitions, 1000 chunk |
| **EOD Settlement** | 139ms | 5 tenants, 10K txns each |
| **Outbox Housekeeping** | < 500ms | 30-day retention, 10K batch |
| **Checkpoint Overhead** | < 1% | Per-chunk JSON write |
| **DLQ Isolation** | 100% | Zero impact on successful items |

### Running Benchmarks
```bash
dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job BatchBenchmark
```

---

## Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| Job stuck in STARTING | Partition creation failed | Check `batch_staging_items` has PENDING items |
| High DLQ rate | Poison pills or downstream outage | Check `batch_dead_letters.error_message` |
| Settlement discrepancy | Data mismatch | Compare `outbox_events` vs external source |
| Slow checkpoint | DB contention | Increase `ChunkSize`, reduce partition count |
| Hangfire job not running | Cron misconfigured | Verify `RecurringJob` registration, server time |