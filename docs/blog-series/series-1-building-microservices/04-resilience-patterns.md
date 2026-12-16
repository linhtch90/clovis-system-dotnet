---
title: "Part 4: Resilience Patterns — Polly Circuit Breaker, Bulkhead, Timeout, Retry"
series: "Series 1: Building .NET Microservices from Scratch"
tags: [.net10, polly, resilience, circuit-breaker, bulkhead, timeout, retry]
date: 2026-02-05
---

## TL;DR

Build a production-grade resilience platform (`Clovis.Observability.Resilience`) using Polly v8 standard handlers with OpenTelemetry metrics, health checks, and chaos-ready configuration.

## Why Polly v8?

- **Standard Resilience Handler** — One-line config for circuit breaker, bulkhead, timeout, retry
- **OpenTelemetry Metrics** — Built-in `clovis.resilience.*` counters
- **Health Checks** — Circuit breaker state exposed via `/health`
- **Chaos Ready** — `Polly.Contrib.Simmy` for fault injection

## Configuration Model

```csharp
public sealed class ClovisResilienceOptions
{
    public const string SectionName = "Clovis:Resilience";

    public CircuitBreakerOptions CircuitBreaker { get; init; } = new();
    public BulkheadOptions Bulkhead { get; init; } = new();
    public TimeoutOptions Timeout { get; init; } = new();
    public RetryOptions Retry { get; init; } = new();
    public RateLimiterOptions RateLimiter { get; init; } = new();
}

public sealed class CircuitBreakerOptions
{
    public bool Enabled { get; init; } = true;
    public double FailureRatio { get; init; } = 0.5;
    public int MinimumThroughput { get; init; } = 10;
    public TimeSpan SamplingDuration { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan BreakDuration { get; init; } = TimeSpan.FromSeconds(30);
}
```

## Resilience Registry with OTel Metrics

```csharp
public sealed class ClovisResilienceRegistry : IDisposable
{
    private readonly Polly.ResiliencePipelineProvider<string> _pipelineProvider;
    private readonly Meter _meter;
    private readonly Counter<long> _circuitBreakerStateChanges;
    private readonly Counter<long> _bulkheadRejections;
    private readonly Counter<long> _timeouts;
    private readonly Counter<long> _retries;

    public ClovisResilienceRegistry(IOptions<ClovisResilienceOptions> options)
    {
        var opts = options.Value;
        _meter = new Meter("Clovis.Resilience");

        _circuitBreakerStateChanges = _meter.CreateCounter<long>(
            "clovis.resilience.circuit_breaker.state_changes");
        _bulkheadRejections = _meter.CreateCounter<long>(
            "clovis.resilience.bulkhead.rejections");
        _timeouts = _meter.CreateCounter<long>(
            "clovis.resilience.timeouts");
        _retries = _meter.CreateCounter<long>(
            "clovis.resilience.retries");

        var builder = new ResiliencePipelineBuilder();

        if (opts.CircuitBreaker.Enabled)
        {
            builder.AddCircuitBreaker(new CircuitBreakerStrategyOptions
            {
                FailureRatio = opts.CircuitBreaker.FailureRatio,
                MinimumThroughput = opts.CircuitBreaker.MinimumThroughput,
                SamplingDuration = opts.CircuitBreaker.SamplingDuration,
                BreakDuration = opts.CircuitBreaker.BreakDuration,
                OnOpened = _ => { _circuitBreakerStateChanges.Add(1, new("state", "open")); return default; },
                OnClosed = _ => { _circuitBreakerStateChanges.Add(1, new("state", "closed")); return default; },
                OnHalfOpened = _ => { _circuitBreakerStateChanges.Add(1, new("state", "half_open")); return default; }
            });
        }

        if (opts.Bulkhead.Enabled)
        {
            builder.AddConcurrencyLimiter(new ConcurrencyLimiterStrategyOptions
            {
                PermitLimit = opts.Bulkhead.MaxParallelism,
                QueueLimit = opts.Bulkhead.MaxQueuingActions,
                OnRejected = _ => { _bulkheadRejections.Add(1); return default; }
            });
        }

        if (opts.Timeout.Enabled)
        {
            builder.AddTimeout(new TimeoutStrategyOptions
            {
                Timeout = opts.Timeout.DefaultTimeout,
                OnTimeout = _ => { _timeouts.Add(1); return default; }
            });
        }

        if (opts.Retry.Enabled)
        {
            builder.AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = opts.Retry.MaxRetries,
                Delay = opts.Retry.BaseDelay,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                MaxDelay = opts.Retry.MaxDelay,
                OnRetry = args => { _retries.Add(1, new("attempt", args.AttemptNumber)); return default; }
            });
        }

        _pipelineProvider = new Polly.ResiliencePipelineProvider<string>(new[]
        {
            new KeyValuePair<string, Polly.ResiliencePipeline>("default", builder.Build())
        });
    }

    public Polly.ResiliencePipeline DefaultPipeline => _pipelineProvider.GetPipeline("default");
}
```

## Health Check — Circuit Breaker State

```csharp
public sealed class ResilienceHealthCheck : IHealthCheck
{
    private readonly ClovisResilienceRegistry _registry;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        var state = _registry.DefaultPipeline.GetState<CircuitBreakerState>();

        return Task.FromResult(state switch
        {
            CircuitBreakerState.Open => HealthCheckResult.Degraded("Circuit breaker is open"),
            CircuitBreakerState.HalfOpen => HealthCheckResult.Degraded("Circuit breaker is half-open"),
            _ => HealthCheckResult.Healthy("All resilience policies operational")
        });
    }
}
```

**Response:**
```json
{
  "status": "Degraded",
  "results": {
    "resilience": {
      "status": "Degraded",
      "description": "Circuit breaker is open"
    }
  }
}
```

## HTTP Client Integration — One Line

```csharp
builder.Services.AddHttpClient("risk-engine", client =>
{
    client.BaseAddress = new Uri("http://localhost:8082/");
    client.Timeout = TimeSpan.FromSeconds(10);
})
.AddHttpMessageHandler<CorrelationPropagationHandler>()
.AddStandardResilienceHandler(o =>
{
    o.CircuitBreaker.FailureRatio = 0.5;
    o.CircuitBreaker.MinimumThroughput = 10;
    o.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(30);
    o.TotalRequestTimeout.Timeout = TimeSpan.FromMilliseconds(25); // RiskEngine deadline
    o.Retry.MaxRetryAttempts = 3;
    o.Retry.Delay = TimeSpan.FromMilliseconds(100);
    o.Retry.BackoffType = DelayBackoffType.Exponential;
    o.Retry.UseJitter = true;
});
```

## Chaos Engineering with Simmy

```csharp
// 50% failure injection
var chaosPolicy = MonkeyPolicy.InjectFaultAsync(
    new HttpRequestException("Simulated outage"),
    injectionRate: 0.5);

await chaosPolicy.ExecuteAsync(() => httpClient.GetAsync("/api/v1/risk/evaluate"));

// Latency injection (400ms delay)
var latencyPolicy = MonkeyPolicy.InjectLatencyAsync(
    TimeSpan.FromMilliseconds(400),
    injectionRate: 0.3);

// Combine
var combined = Policy.WrapAsync(chaosPolicy, latencyPolicy);
```

**Test Example:**
```csharp
[Fact]
public async Task RiskEngineOutage_CircuitBreakerOpens()
{
    var client = _factory.CreateClient("risk-engine");
    var request = new RiskEvaluationRequest(...);

    var exceptions = 0;
    for (int i = 0; i < 20; i++)
    {
        try { await client.PostAsJsonAsync("/api/v1/risk/evaluate", request); }
        catch { exceptions++; }
    }

    Assert.True(exceptions > 10, "Circuit breaker should trip");
}
```

## What's Next

[Part 5: Two-Tier Near-Cache — MemoryCache + Redis + Pub/Sub Invalidation](series-1-building-microservices/05-two-tier-cache.md) — Building a high-performance cache with L1 MemoryCache, L2 Redis, stampede protection, and Pub/Sub invalidation.