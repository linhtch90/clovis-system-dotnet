---
title: "Part 5: Production Profiling — Flamegraphs, ETW, Linux perf"
series: "Series 4: Performance Engineering & JVM/.NET Profiling Lab"
tags: [.net10, profiling, flamegraph, etw, linux-perf, production, observability]
date: 2026-06-18
---

## TL;DR

Production-grade profiling with flamegraphs, ETW (Windows), Linux perf, and continuous profiling — all without impacting production traffic.

## Profiling Stack

| Tool | Platform | Use Case | Overhead |
|------|----------|----------|----------|
| **dotnet-trace** | Cross-platform | CPU, GC, allocations | ~2-5% |
| **dotnet-counters** | Cross-platform | Real-time metrics | <1% |
| **dotnet-gcdump** | Cross-platform | Heap analysis | Pause |
| **Perf + Flamegraph** | Linux | CPU, locks, syscalls | ~1-3% |
| **ETW + PerfView** | Windows | Deep CLR analysis | ~5% |
| **Continuous Profiler** | Both | 24/7 production | ~1% |

## Linux Perf + Flamegraph

### Recording

```bash
# 1. Install perf and flamegraph tools
sudo apt-get install linux-tools-$(uname -r) linux-tools-generic
git clone https://github.com/brendangregg/FlameGraph.git

# 2. Record with perf (30 seconds)
sudo perf record -g -p <PID> -- sleep 30

# 3. Generate flamegraph
sudo perf script | ./FlameGraph/stackcollapse-perf.pl | ./FlameGraph/flamegraph.pl > flame.svg

# 4. Open in browser
open flame.svg
```

### Production-Safe Recording

```bash
# Low-overhead continuous profiling (1% CPU)
sudo perf record -g --call-graph dwarf -F 99 -p <PID> -o perf.data -- sleep 60

# Or use systemd-run for isolation
sudo systemd-run --scope -p MemoryMax=1G \
  perf record -g -p <PID> -o /var/tmp/perf.data -- sleep 300
```

### Analyzing Flamegraphs

```
Flamegraph Reading Guide:
┌─────────────────────────────────────────────────────────────┐
│  X-axis: Population (not time!) - wider = more samples      │
│  Y-axis: Stack depth - top = leaf function                  │
│  Color: Random (can customize by module)                    │
│                                                             │
│  Wide plateaus = Hot spots (optimization targets)           │
│  "GC" frames = Garbage collection time                      │
│  "JIT" frames = Compilation overhead                        │
│  "Lock" / "Monitor" = Contention                           │
│  "Socket" / "Http" = I/O wait                               │
└─────────────────────────────────────────────────────────────┘
```

### Common Patterns

| Pattern | Diagnosis | Action |
|---------|-----------|--------|
| **Wide `GC.Collect`** | Allocation pressure | Reduce allocations, pool objects |
| **Wide `Monitor.Enter`** | Lock contention | Reduce critical sections, use `ConcurrentDictionary` |
| **Wide `JIT_Compile`** | Cold start / tiered compilation | Enable R2R+PGO |
| **Wide `Socket.Read`** | Downstream latency | Circuit breaker, timeout tuning |
| **Wide `JsonSerializer`** | Serialization overhead | Use `Utf8JsonWriter` / source generators |

## ETW + PerfView (Windows)

### Recording

```bash
# 1. Download PerfView
# https://github.com/microsoft/perfview/releases

# 2. Collect trace (30 seconds)
PerfView.exe /NoGui /Collect /CircularMB:1000 /Zip /OutputFile:trace.etl

# 3. Analyze
PerfView.exe trace.etl
```

### Key PerfView Views

| View | Purpose |
|------|---------|
| **GC Heap** | Object allocation stacks, retention paths |
| **CPU Stacks** | CPU sampling with call stacks |
| **GC Stats** | Gen 0/1/2 collections, pause times |
| **JIT Stats** | Compilation time, method counts |
| **Thread Time** | Thread utilization, blocking |

### GC Heap Analysis

```
PerfView GC Heap > Allocation Stacks:
┌─────────────────────────────────────────────────────────────┐
│ 1. Group by: Type Name                                      │
│ 2. Sort by: Alloc Size (descending)                         │
│ 3. Top allocators:                                          │
│    - byte[] (ArrayPool)          45%                        │
│    - string (JSON serialization)  23%                       │
│    - TransactionReceipt          12%                        │
│    - RiskCheckResult             8%                         │
│                                                             │
│ 4. Drill into: byte[] → Allocation Stacks                   │
│    - ArrayPool.Rent() → JsonSerializer.Serialize()          │
│    - Fix: Reuse buffers, avoid intermediate allocations     │
└─────────────────────────────────────────────────────────────┘
```

## Continuous Profiling in Production

### Pyroscope / Grafana Profiler

```yaml
# docker-compose.yml
services:
  pyroscope:
    image: grafana/pyroscope:1.5.0
    ports:
      - "4040:4040"
    volumes:
      - pyroscope-data:/var/lib/pyroscope
    environment:
      PYROSCOPE_STORAGE_TYPE: filesystem
```

### .NET Pyroscope Agent

```bash
# Install agent
dotnet tool install --global Pyroscope.DotNet

# Run with agent
PYROSCOPE_SERVER_ADDRESS=http://pyroscope:4040 \
PYROSCOPE_APPLICATION_NAME=clovis-risk-engine \
PYROSCOPE_PROFILER_TYPES=cpu,alloc,lock \
dotnet Pyroscope.DotNet attach --pid <PID>
```

### Kubernetes Integration

```yaml
apiVersion: v1
kind: ConfigMap
metadata:
  name: pyroscope-config
data:
  pyroscope.yml: |
    server:
      http_listen_port: 4040
    storage:
      filesystem:
        path: /var/lib/pyroscope
---
apiVersion: apps/v1
kind: DaemonSet
metadata:
  name: pyroscope-agent
spec:
  selector:
    matchLabels:
      app: pyroscope-agent
  template:
    metadata:
      labels:
        app: pyroscope-agent
    spec:
      containers:
      - name: agent
        image: grafana/pyroscope-dotnet:1.5.0
        env:
        - name: PYROSCOPE_SERVER_ADDRESS
          value: http://pyroscope.monitoring:4040
        - name: PYROSCOPE_APPLICATION_NAME
          valueFrom:
            fieldRef:
              fieldPath: metadata.labels['app']
        volumeMounts:
        - name: proc
          mountPath: /host/proc
          readOnly: true
      volumes:
      - name: proc
        hostPath:
          path: /proc
```

## CPU Profiling with dotnet-trace

```bash
# 1. Collect trace
dotnet-trace collect --process-id <PID> \
  --providers Microsoft-Windows-DotNETRuntime:4:5 \
  -- Microsoft-Windows-DotNETRuntime:4:5 \
  --duration 00:01:00 \
  --output trace.nettrace

# 2. Convert to speedscope
dotnet-trace convert --format Speedscope trace.nettrace

# 3. Open in speedscope.app
npx speedscope trace.speedscope.json
```

## Allocation Profiling

```bash
# GC Dump (heap snapshot)
dotnet-gcdump collect --process-id <PID> --output heap.gcdump

# Analyze with dotnet-gcdump
dotnet-gcdump report heap.gcdump --type-statistics
dotnet-gcdump report heap.gcdump --roots

# Convert to PerfView format
dotnet-gcdump export heap.gcdump --format perfview
```

## Lock Contention Analysis

```bash
# Perf lock contention
sudo perf record -g -e lock:contention_begin -p <PID> -- sleep 30

# Or use dotnet-trace with lock provider
dotnet-trace collect --process-id <PID> \
  --providers Microsoft-Windows-DotNETRuntime:4:5 \
  --providers System.Threading.LockContention:4:5 \
  --duration 00:01:00
```

## CI/CD Integration

```yaml
# .github/workflows/profiling.yml
name: Production Profiling

on:
  schedule:
    - cron: '0 3 * * 0'  # Weekly Sunday 3AM
  workflow_dispatch:

jobs:
  profile:
    runs-on: ubuntu-latest
    timeout-minutes: 60
    steps:
      - name: Deploy to staging
        run: kubectl apply -k k8s/overlays/staging
      
      - name: Wait for rollout
        run: kubectl rollout status deployment -n clovis-system --timeout=5m
      
      - name: Run load test
        run: |
          docker run -i grafana/k6 run - < tests/k6/profile-load.js
      
      - name: Collect profiles
        run: |
          kubectl exec -n clovis-system deploy/risk-engine -- \
            dotnet-trace collect -p 1 -o trace.nettrace --duration 00:02:00
          kubectl cp clovis-system/risk-engine-xxx:trace.nettrace ./trace.nettrace
      
      - name: Generate flamegraph
        run: |
          dotnet-trace convert --format Speedscope trace.nettrace
          npx speedscope trace.speedscope.json -o flame.svg
      
      - name: Upload artifacts
        uses: actions/upload-artifact@v4
        with:
          name: production-profiles
          path: |
            flame.svg
            trace.nettrace
```

## What's Next

[Series 5: Advanced Topics & Production Hardening](series-5-production-hardening/02-multi-tenant-isolation.md) — Multi-tenant isolation, resource quotas, and noisy neighbor protection.