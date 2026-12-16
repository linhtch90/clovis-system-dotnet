---
title: "Part 3: Generational GC / ZGC Equivalent — .NET GC Tuning"
series: "Series 4: Performance Engineering & JVM/.NET Profiling Lab"
tags: [.net10, gc, garbage-collection, memory, performance, allocations]
date: 2026-06-04
---

## TL;DR

Master .NET 10 garbage collection: Server GC, `DOTNET_GCHeapHardLimit`, PGO, allocation optimization, and zero-GC hot paths for sub-millisecond latency.

## .NET GC vs JVM GC

| Feature | JVM (ZGC/G1) | .NET 10 GC |
|---------|--------------|------------|
| **Generations** | 2 (Young, Old) | **3 (Gen 0, 1, 2)** |
| **Compaction** | Incremental | **Full compaction** |
| **Pause Times** | < 1ms (ZGC) | **< 1ms (Gen 0)** |
| **Heap Limit** | `-Xmx` | `DOTNET_GCHeapHardLimit` |
| **Background GC** | Yes | **Server GC = Yes** |
| **Pinned Objects** | Handles | **GCHandle / fixed** |

## Server GC Configuration

```dockerfile
# Dockerfile.env
ENV DOTNET_GCServer=1              # Server GC (multi-threaded)
ENV DOTNET_GCConcurrent=1          # Background GC
ENV DOTNET_GCHeapHardLimit=536870912  # 512MB hard limit
ENV DOTNET_GCLOHThreshold=0        # LOH threshold (0 = default)
ENV DOTNET_GCCpuGroup=1            # CPU group affinity
```

**Server GC vs Workstation GC:**
| Metric | Workstation | Server |
|--------|-------------|--------|
| **GC Threads** | 1 | **N (CPU cores)** |
| **Heap Segments** | 1 | **N (per CPU)** |
| **Throughput** | Baseline | **+30-50%** |
| **Latency** | Lower | Slightly higher Gen 2 |

## Generational GC Deep Dive

```
┌─────────────────────────────────────────────────────────────┐
│                    .NET HEAP STRUCTURE                       │
├─────────────────────────────────────────────────────────────┤
│  Gen 0 (Ephemeral)     │  New objects, < 256KB              │
│  ──────────────────────│  Collected every ~1-10ms           │
│  Gen 1 (Buffer)        │  Survived 1 Gen 0 collection       │
│  ──────────────────────│  Collected every ~10-100ms         │
│  Gen 2 (Old)           │  Long-lived objects                │
│  ──────────────────────│  Full GC = Gen 0 + 1 + 2           │
│  LOH (Large Object)    │  > 85KB (arrays, strings)          │
│  ──────────────────────│  Not compacted (by default)        │
│  POH (Pinned Object)   │  .NET 5+ pinned objects            │
└─────────────────────────────────────────────────────────────┘
```

**Collection Triggers:**
| Generation | Trigger | Typical Interval |
|------------|---------|------------------|
| **Gen 0** | Budget exhausted (256KB-4MB) | 1-10ms |
| **Gen 1** | Gen 0 survived | 10-100ms |
| **Gen 2** | Gen 1 survived / LOH pressure | Seconds-minutes |

## Allocation Optimization — Zero-GC Hot Paths

### 1. ValueTask for Synchronous Completion

```csharp
// Before: Task<T> always allocates
public async Task<TValue?> GetAsync(TKey key)
{
    if (_l1Cache.TryGetValue(key, out var value))
        return value;  // Allocates Task<TValue>
    
    return await FetchFromDbAsync(key);
}

// After: ValueTask<T> - zero allocation for sync completion
public async ValueTask<TValue?> GetAsync(TKey key)
{
    if (_l1Cache.TryGetValue(key, out var value))
        return value;  // Zero allocation!
    
    return await FetchFromDbAsync(key);
}
```

### 2. ArrayPool for Buffer Reuse

```csharp
public sealed class JsonSerializerHelper
{
    private static readonly ArrayPool<byte> _bufferPool = ArrayPool<byte>.Shared;
    
    public static byte[] SerializeToUtf8Bytes<T>(T value)
    {
        var buffer = _bufferPool.Rent(4096);
        try
        {
            var bytesWritten = JsonSerializer.SerializeUtf8(buffer, value);
            return buffer[..bytesWritten].ToArray();  // Copy only needed
        }
        finally
        {
            _bufferPool.Return(buffer);
        }
    }
}
```

### 3. StringBuilder vs String Interpolation

```csharp
// Bad: Multiple allocations
var log = $"Request {correlationId} for tenant {tenantId} took {elapsed}ms";

// Good: StringBuilder (reused via pool)
var sb = StringBuilderPool.Shared.Rent();
try
{
    sb.Append("Request ").Append(correlationId)
      .Append(" for tenant ").Append(tenantId)
      .Append(" took ").Append(elapsed).Append("ms");
    logger.LogInformation(sb.ToString());
}
finally
{
    StringBuilderPool.Shared.Return(sb);
}
```

### 4. Struct vs Class for Hot DTOs

```csharp
// Class - heap allocation + GC pressure
public class TransactionReceipt
{
    public string TransactionId { get; set; }
    public decimal Amount { get; set; }
    // ... 20 fields
}

// Struct - stack allocation, no GC (if < 16 bytes, passed by value)
public readonly struct TransactionReceipt
{
    public string TransactionId { get; init; }
    public decimal Amount { get; init; }
    // ... 
}

// For larger structs, use readonly struct + pass by ref
public readonly struct LargeReceipt
{
    public string TransactionId { get; init; }
    // ... 30 fields
}

// Usage
void Process(in LargeReceipt receipt) { ... }  // Pass by ref, no copy
```

## Hot Path: Ledger Commit — Zero Allocation

```csharp
public async ValueTask<LedgerCommitResult> ProcessTransactionAsync(...)
{
    // Reusable command object (ThreadStatic or pool)
    var cmd = CommandPool.Rent();
    try
    {
        cmd.CommandText = @"
            UPDATE account_balances 
            SET available_balance = available_balance - @amt, 
                version = version + 1
            WHERE account_id = @id AND version = @ver";
        
        cmd.Parameters.Clear();
        cmd.Parameters.AddWithValue("@amt", amount);
        cmd.Parameters.AddWithValue("@id", accountId);
        cmd.Parameters.AddWithValue("@ver", expectedVersion);
        
        var rows = await cmd.ExecuteNonQueryAsync();
        return rows > 0 ? LedgerCommitResult.Success : LedgerCommitResult.ConcurrencyConflict;
    }
    finally
    {
        CommandPool.Return(cmd);
    }
}
```

## PGO (Profile-Guided Optimization) + GC

```dockerfile
# Build with PGO
RUN dotnet publish -c Release \
    -p:TieredPGO=true \
    -p:OptimizePGO=true \
    -p:PublishReadyToRun=true

# Runtime GC + PGO synergy
ENV DOTNET_TieredPGO=1
ENV DOTNET_TC_QuickJitForLoops=1
ENV DOTNET_ReadyToRun=1
```

**PGO + GC Synergy:**
- PGO optimizes hot paths → fewer allocations
- Fewer allocations → less GC pressure
- Less GC → more CPU for request processing
- **Compound effect: 15-20% throughput improvement**

## GC Monitoring & Alerting

```promql
# Gen 0 collections per second
rate(dotnet_gc_gen0_collections_total[1m])

# Gen 1 collections per second  
rate(dotnet_gc_gen1_collections_total[1m])

# Gen 2 collections per second (should be ~0 in steady state)
rate(dotnet_gc_gen2_collections_total[1m])

# Heap size
dotnet_gc_heap_size_bytes

# Allocation rate
rate(dotnet_gc_allocation_rate_bytes_total[1m])

# GC pause duration (percentile)
histogram_quantile(0.99, rate(dotnet_gc_pause_duration_seconds_bucket[1m]))
```

**Alerting Rules:**
```yaml
groups:
- name: gc-alerts
  rules:
  - alert: Gen2GCTooFrequent
    expr: rate(dotnet_gc_gen2_collections_total[5m]) > 0.1
    for: 5m
    labels:
      severity: warning
    annotations:
      summary: "Gen 2 GC every {{ printf \"%.0f\" (1/rate) }} seconds"
      
  - alert: HighAllocationRate
    expr: rate(dotnet_gc_allocation_rate_bytes_total[5m]) > 500000000
    for: 5m
    labels:
      severity: warning
    annotations:
      summary: "Allocation rate {{ printf \"%.0f\" rate }} MB/s"
      
  - alert: HeapNearLimit
    expr: dotnet_gc_heap_size_bytes / 536870912 > 0.9
    for: 2m
    labels:
      severity: critical
    annotations:
      summary: "Heap at {{ printf \"%.1f%%\" (value * 100) }} of limit"
```

## Allocation Profiling

```bash
# dotnet-counters for real-time
dotnet-counters monitor --process-id <pid> --counters System.Runtime

# dotnet-trace for detailed analysis
dotnet trace collect --process-id <pid> \
  --providers Microsoft-Windows-DotNETRuntime:4:5 \
  -- Microsoft-Windows-DotNETRuntime:4:5

# PerfView for deep analysis
# 1. Collect: PerfView /GCCollectOnly /CircularMB:1000 /Zip /OutputFile:gc.etl
# 2. Analyze: GC Heap > Allocation Stacks
```

## What's Next

[Part 4: ReadyToRun + PGO — .NET's AppCDS Equivalent](series-4-performance-lab/04-r2r-pgo.md) — Crossgen2, TieredPGO, Docker multi-stage, and cold start optimization.