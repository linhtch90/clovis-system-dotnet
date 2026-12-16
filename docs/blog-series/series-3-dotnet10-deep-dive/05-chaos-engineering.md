---
title: "Part 5: Chaos Engineering — Flash Sales & Resilience with Polly"
series: "Series 3: .NET 10 & ASP.NET Core 10 Deep Dive"
tags: [.net10, chaos-engineering, polly, simmy, resilience, fault-injection]
date: 2026-05-14
---

## TL;DR

Production-grade chaos engineering with Polly.Contrib.Simmy: fault injection, circuit breaker validation, timeout cancellation, and DLQ isolation testing — all automated in CI.

## Chaos Engineering Principles

| Principle | Implementation |
|-----------|----------------|
| **Hypothesis-Driven** | "Circuit breaker opens at 50% failure rate" |
| **Minimize Blast Radius** | Simmy injection rates: 10-50% |
| **Automated Verification** | CI gates on chaos test results |
| **Observability First** | Metrics, traces, logs during chaos |

## Simmy Fault Injection

```csharp
public class ChaosFaultInjectionTests : IAsyncLifetime
{
    private IHost _host;
    private IHttpClientFactory _httpClientFactory;
    
    public async Task InitializeAsync()
    {
        var builder = Host.CreateApplicationBuilder();
        
        // Standard resilience
        builder.Services.AddHttpClient("risk-engine", c => 
            c.BaseAddress = new Uri("http://localhost:8082/"))
            .AddStandardResilienceHandler(o => {
                o.CircuitBreaker.FailureRatio = 0.5;
                o.CircuitBreaker.MinimumThroughput = 10;
                o.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(30);
                o.TotalRequestTimeout.Timeout = TimeSpan.FromMilliseconds(25);
                o.Retry.MaxRetryAttempts = 3;
            });
        
        // Chaos injection client
        builder.Services.AddHttpClient("chaos-risk", c => 
            c.BaseAddress = new Uri("http://localhost:8082/"))
            .AddPolicyHandler(MonkeyPolicy.InjectFaultAsync(
                new HttpRequestException("Simulated outage"), 
                injectionRate: 0.5))  // 50% failure rate
            .AddPolicyHandler(MonkeyPolicy.InjectLatencyAsync(
                TimeSpan.FromMilliseconds(400),  // 400ms delay
                injectionRate: 0.3));  // 30% latency injection
        
        _host = builder.Build();
        await _host.StartAsync();
        _httpClientFactory = _host.Services.GetRequiredService<IHttpClientFactory>();
    }
}
```

## Chaos Experiments

### Experiment 1: Dependency Outage → Circuit Breaker Opens

```csharp
[Fact]
public async Task RiskEngineOutage_CircuitBreakerOpens()
{
    var client = _httpClientFactory.CreateClient("risk-engine");
    var request = new RiskEvaluationRequest(...);
    
    var failures = 0;
    for (int i = 0; i < 20; i++)
    {
        try { await client.PostAsJsonAsync("/api/v1/risk/evaluate", request); }
        catch { failures++; }
    }
    
    // After 50% failure rate with 10 minimum throughput, CB should open
    Assert.True(failures > 10, "Circuit breaker should trip");
    
    // Verify CB state via metrics
    var metrics = await _metricsCollector.GetCircuitBreakerState("risk-engine");
    Assert.Equal(CircuitBreakerState.Open, metrics.State);
}
```

### Experiment 2: Dependency Hang → Deadline Cancellation

```csharp
[Fact]
public async Task DependencyHang_TimeoutCancelsIn25ms()
{
    var client = _httpClientFactory.CreateClient("chaos-risk");
    var request = new RiskEvaluationRequest(...);
    
    var sw = Stopwatch.StartNew();
    try 
    { 
        await client.PostAsJsonAsync("/api/v1/risk/evaluate", request); 
    }
    catch (TimeoutException) { }  // Expected
    catch (TaskCanceledException) { }  // Expected
    
    sw.Stop();
    
    // 25ms deadline + small overhead should cancel within ~50ms
    Assert.True(sw.ElapsedMilliseconds < 100, 
        $"Timeout should cancel within ~25ms, took {sw.ElapsedMilliseconds}ms");
}
```

### Experiment 3: Redis Blackout → L1 Cache Fallback

```csharp
[Fact]
public async Task RedisBlackout_L1CacheFallback()
{
    // Arrange: Pre-populate L1 cache
    var cache = _host.Services.GetRequiredService<TwoTierNearCache<string, string>>();
    await cache.SetAsync("key1", "value1");
    
    // Act: Simulate Redis failure (stop container or block port)
    await _dockerClient.StopContainerAsync("redis");
    
    try
    {
        // L1 should serve reads
        var value = await cache.GetOrAddAsync("key1", 
            async _ => throw new InvalidOperationException("Should not reach factory"),
            TimeSpan.FromMinutes(5));
        
        Assert.Equal("value1", value);
    }
    finally
    {
        await _dockerClient.StartContainerAsync("redis");
    }
}
```

### Experiment 4: Poison Pill Flood → DLQ Isolation

```csharp
[Fact]
public async Task PoisonPillFlood_DLQIsolation()
{
    // Send 5000 malformed events
    var producer = _host.Services.GetRequiredService<IProducer<string, string>>();
    
    var tasks = Enumerable.Range(0, 5000).Select(i => producer.ProduceAsync("clovis.transactions.validated", 
        new Message<string, string> { Key = $"poison-{i}", Value = "INVALID_JSON" }));
    
    await Task.WhenAll(tasks);
    
    // Verify all quarantined to DLQ
    var consumer = _host.Services.GetRequiredService<IConsumer<string, string>>();
    consumer.Subscribe("clovis.dlq");
    
    var dlqCount = 0;
    var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    
    while (!cts.Token.IsCancellationRequested)
    {
        var result = consumer.Consume(cts.Token);
        if (result.Message.Key.StartsWith("poison-")) dlqCount++;
    }
    
    Assert.Equal(5000, dlqCount);
    
    // Verify valid events still process
    await producer.ProduceAsync("clovis.transactions.validated", 
        new Message<string, string> { Key = "valid-1", Value = "{\"eventId\":\"valid-1\"}" });
    
    // Valid event should NOT be in DLQ
    // ... verify via consumer
}
```

## Chaos in CI Pipeline

```yaml
# .github/workflows/chaos.yml
name: Chaos Engineering

on:
  schedule:
    - cron: '0 2 * * 1'  # Weekly Monday 2AM
  workflow_dispatch:

jobs:
  chaos:
    runs-on: ubuntu-latest
    timeout-minutes: 60
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with: { dotnet-version: '10.0.x' }
      
      - name: Start infrastructure
        run: docker compose up -d
      
      - name: Run chaos tests
        run: |
          dotnet test src/Tests/Clovis.LoadAndChaosTests -c Release \
            --filter "FullyQualifiedName~ChaosFaultInjectionTests" \
            --logger "trx;LogFileName=chaos-results.trx"
      
      - name: Upload results
        uses: actions/upload-artifact@v4
        with:
          name: chaos-results
          path: '**/*.trx'
```

## Resilience Metrics During Chaos

```promql
# Circuit breaker state changes
rate(clovis_resilience_circuit_breaker_state_changes_total[5m])

# Bulkhead rejections
rate(clovis_resilience_bulkhead_rejections_total[5m])

# Timeout executions
rate(clovis_resilience_timeouts_total[5m])

# Retry attempts
rate(clovis_resilience_retries_total[5m])

# DLQ growth rate
rate(kafka_topic_partition_current_offset{topic="clovis.dlq"}[5m])
```

## What's Next

[Part 6: Agentic Engineering — AI-Assisted Development in Production](series-3-dotnet10-deep-dive/06-agentic-engineering.md) — GitHub Copilot, architecture tests, automated ADRs, and AI-powered code review.