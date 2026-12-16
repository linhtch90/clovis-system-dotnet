---
title: "Part 1: Benchmarking .NET 10 — BenchmarkDotNet, HdrHistogram, ETW/perf"
series: "Series 4: Performance Engineering & JVM/.NET Profiling Lab"
tags: [.net10, benchmarkdotnet, profiling, etw, perf, hdrhistogram]
date: 2026-05-07
---

## TL;DR

Production-grade benchmarking with BenchmarkDotNet, HdrHistogram for latency distributions, and ETW/perf for CPU/memory profiling — all integrated in CI.

## BenchmarkDotNet Configuration

```csharp
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net10, baseline: true)]
[Config(typeof(BenchmarkConfig))]
public class HighLoadLatencyBenchmark
{
    [Benchmark]
    [Arguments(10000)]
    public async Task ThroughputBenchmark(int concurrentTransactions) { ... }

    [Benchmark]
    [Arguments(1000)]
    public async Task LatencyBenchmark(int iterations) { ... }
}

public class BenchmarkConfig : ManualConfig
{
    public BenchmarkConfig()
    {
        AddJob(Job.Default
            .WithRuntime(CoreRuntime.Core10)
            .WithIterationCount(10)
            .WithWarmupCount(5)
            .WithInvocationCount(1000));
    }
}
```

## HdrHistogram Integration

```csharp
// Custom diagnoser for HdrHistogram
public class HdrHistogramDiagnoser : IDiagnoser
{
    public void Handle(HostSignal signal, DiagnoserAction action) { ... }
    
    public IEnumerable<Metric> ProcessResults(Benchmark benchmark, ...)
    {
        yield return new Metric("P50", histogram.GetValueAtPercentile(50));
        yield return new Metric("P95", histogram.GetValueAtPercentile(95));
        yield return new Metric("P99", histogram.GetValueAtPercentile(99));
        yield return new Metric("P999", histogram.GetValueAtPercentile(99.9));
    }
}
```

## Running Benchmarks

```bash
# Throughput
dotnet run -c Release --project src/Tests/Clovis.LoadAndChaosTests -- --job ThroughputBenchmark

# Memory
dotnet run -c Release -- --job ThroughputBenchmark --memory

# GC
dotnet run -c Release -- --job ThroughputBenchmark --gc

# Hardware counters (Linux)
dotnet run -c Release -- --job ThroughputBenchmark --hardwarecounters
```

## ETW / Perf Profiling

### Linux perf + Flamegraph
```bash
# Record
sudo perf record -g -p <pid> -- sleep 30

# Generate flamegraph
sudo perf script | ./flamegraph.pl > flame.svg
```

### .NET trace
```bash
dotnet trace collect --process-id <pid> \
  --providers Microsoft-DotNETCore-SampleProfiler \
  -- Microsoft-Windows-DotNETRuntime
```

## CI Integration

```yaml
- name: Run benchmarks
  run: |
    dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job ThroughputBenchmark
    dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job BatchBenchmark

- name: Upload results
  uses: actions/upload-artifact@v4
  with:
    name: benchmark-results
    path: '**/BenchmarkDotNet.Artifacts/**'
```

## What's Next

[Part 2: Little's Law & USL — Capacity Planning](series-4-performance-lab/02-littles-law-usl.md) — Queueing theory for capacity planning.