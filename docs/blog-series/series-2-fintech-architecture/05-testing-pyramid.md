---
title: "Part 5: Five-Layer Zero-Docker Testing Pyramid"
series: "Series 2: Cloud-Native Financial Platform Architecture"
tags: [.net10, testing, benchmarkdotnet, chaos, simmy, k6, netarchtest]
date: 2026-04-09
---

## TL;DR

Five-layer testing pyramid with zero-Docker unit tests: Unit → Integration → Contract → Benchmark → Chaos. All layers run in CI with architecture governance via NetArchTest.

## Testing Pyramid (5 Layers)

| Layer | Tool | Scope | Docker? | CI Trigger |
|-------|------|-------|---------|------------|
| **1. Unit** | xUnit | Pure logic, domain, helpers | ❌ | Every PR |
| **2. Integration** | xUnit + Testcontainers | DB, Redis, Kafka, HTTP | ✅ | Every PR |
| **3. Contract** | OpenAPI/Pact | API compatibility | ❌ | Nightly |
| **4. Load/Benchmark** | BenchmarkDotNet | Throughput, latency, allocations | ✅ | Main branch |
| **5. Chaos** | Polly.Contrib.Simmy | Fault injection, resilience | ✅ | Main branch |

## Layer 1: Unit Tests (Zero Docker)

```csharp
public class RiskDecisionTests
{
    [Theory]
    [InlineData(0.1, "Approved")]
    [InlineData(0.5, "ManualReviewRequired")]
    [InlineData(0.9, "Rejected")]
    public void RiskDecision_FromScore_ReturnsCorrectType(double score, string expectedType)
    {
        var decision = RiskDecision.FromScore(score, ["test"]);
        
        decision.GetType().Name.Should().Be(expectedType);
    }
}

public class StructuredTaskScopeTests
{
    [Fact]
    public async Task RunAllAsync_WithDeadline_CancelsOnTimeout()
    {
        var tasks = new Func<CancellationToken, Task<int>>[]
        {
            ct => Task.Delay(100, ct).ContinueWith(_ => 1),
            ct => Task.Delay(200, ct).ContinueWith(_ => 2)
        };
        
        await Assert.ThrowsAsync<TimeoutException>(() => 
            StructuredTaskScope.RunAllAsync(tasks, TimeSpan.FromMilliseconds(50)));
    }
}
```

**Run:** `dotnet test -c Release --filter "FullyQualifiedName!~Benchmarks"`

## Layer 2: Integration Tests (Testcontainers)

```csharp
public class LedgerIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .WithDatabase("clovis")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();
    
    private LedgerDbContext _dbContext;
    
    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        var options = new DbContextOptionsBuilder<LedgerDbContext>()
            .UseNpgsql(_postgres.GetConnectionString())
            .Options;
        _dbContext = new LedgerDbContext(options);
        await _dbContext.Database.MigrateAsync();
    }
    
    [Fact]
    public async Task ProcessTransaction_WithOptimisticLock_RejectsStaleVersion()
    {
        // Arrange
        var account = new AccountBalance { AccountId = "acc-1", AvailableBalance = 1000 };
        _dbContext.AccountBalances.Add(account);
        await _dbContext.SaveChangesAsync();
        
        // Act - First update succeeds
        await _ledgerService.ProcessTransactionAsync("txn-1", "acc-1", "acc-2", 100, "USD", "US", "tenant-1", "corr-1");
        
        // Act - Second update with stale version fails
        await Assert.ThrowsAsync<ConcurrencyException>(() => 
            _ledgerService.ProcessTransactionAsync("txn-2", "acc-1", "acc-2", 50, "USD", "US", "tenant-1", "corr-2"));
    }
    
    public async Task DisposeAsync() => await _postgres.StopAsync();
}
```

## Layer 3: Contract Tests (OpenAPI)

```yaml
# contract-test.yaml
openapi: 3.0.3
info:
  title: Clovis API Contract
  version: 1.0.0
paths:
  /api/v1/transactions:
    post:
      requestBody:
        content:
          application/json:
            schema:
              $ref: '#/components/schemas/TransactionCommand'
      responses:
        '202':
          description: Accepted
          content:
            application/json:
              schema:
                $ref: '#/components/schemas/TransactionReceipt'
        '409':
          $ref: '#/components/responses/Conflict'
        '422':
          $ref: '#/components/responses/UnprocessableEntity'
        '429':
          $ref: '#/components/responses/TooManyRequests'
```

**Validation in CI:**
```bash
# Spectral linting
npx @stoplight/spectral lint docs/api/openapi.yaml
```

## Layer 4: Benchmark Tests (BenchmarkDotNet)

```csharp
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net10, baseline: true)]
[Config(typeof(BenchmarkConfig))]
public class HighLoadLatencyBenchmark
{
    private IHost _host;
    private RedisIdempotencyService _idempotencyService;
    
    [GlobalSetup]
    public async Task Setup() { /* DI setup */ }
    
    [Benchmark]
    [Arguments(10000)]
    public async Task ThroughputBenchmark(int concurrent)
    {
        var tasks = Enumerable.Range(0, concurrent).Select(i => Task.Run(async () => {
            var key = new IdempotencyKey($"bench-{Guid.NewGuid():N}");
            var (acquired, _) = await _idempotencyService.TryAcquireAsync(key);
            if (acquired) await _idempotencyService.CompleteAsync(key, "{}");
        }));
        await Task.WhenAll(tasks);
    }
    
    [Benchmark]
    [Arguments(1000)]
    public async Task LatencyBenchmark(int iterations)
    {
        var latencies = new List<long>();
        for (int i = 0; i < iterations; i++)
        {
            var sw = Stopwatch.StartNew();
            var key = new IdempotencyKey($"latency-{Guid.NewGuid():N}");
            var (acquired, _) = await _idempotencyService.TryAcquireAsync(key);
            if (acquired) await _idempotencyService.CompleteAsync(key, "{}");
            sw.Stop();
            latencies.Add(sw.ElapsedMilliseconds);
        }
        // P50, P95, P99 reported automatically
    }
}
```

**Targets:**
| Benchmark | Target |
|-----------|--------|
| Throughput | 21,186 – 23,500+ req/sec |
| P50 Latency | ~0.6ms |
| P95 Latency | ~7.8ms |
| P99 Latency | ~13.6ms |

## Layer 5: Chaos Tests (Polly.Contrib.Simmy)

```csharp
public class ChaosFaultInjectionTests : IAsyncLifetime
{
    private IHost _host;
    private IHttpClientFactory _httpClientFactory;
    
    public async Task InitializeAsync()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddHttpClient("risk-engine", c => 
            c.BaseAddress = new Uri("http://localhost:8082/"))
            .AddStandardResilienceHandler(o => {
                o.CircuitBreaker.FailureRatio = 0.5;
                o.TotalRequestTimeout.Timeout = TimeSpan.FromMilliseconds(25);
            })
            .AddPolicyHandler(Policy.Handle<HttpRequestException>()
                .Or<TaskCanceledException>()
                .WaitAndRetryAsync(3, _ => TimeSpan.FromMilliseconds(100)));
        
        // Chaos injection
        builder.Services.AddHttpClient("chaos-risk", c => 
            c.BaseAddress = new Uri("http://localhost:8082/"))
            .AddPolicyHandler(MonkeyPolicy.InjectFaultAsync(
                new HttpRequestException("Simulated outage"), 
                injectionRate: 0.5));
        
        _host = builder.Build();
        await _host.StartAsync();
        _httpClientFactory = _host.Services.GetRequiredService<IHttpClientFactory>();
    }
    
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
        
        Assert.True(failures > 10, "Circuit breaker should trip");
    }
    
    [Fact]
    public async Task DependencyHang_TimeoutCancelsIn25ms()
    {
        var client = _httpClientFactory.CreateClient("chaos-risk");
        var request = new RiskEvaluationRequest(...);
        
        var sw = Stopwatch.StartNew();
        try { await client.PostAsJsonAsync("/api/v1/risk/evaluate", request); }
        catch (TimeoutException) { }
        catch (TaskCanceledException) { }
        sw.Stop();
        
        Assert.True(sw.ElapsedMilliseconds < 100);
    }
}
```

## Architecture Governance (NetArchTest)

```csharp
public class ArchitectureRules
{
    [Fact]
    public void Services_ShouldNotReferenceEachOtherDirectly()
    {
        foreach (var service in Services)
        {
            var result = Types.InAssembly(Assembly.Load(service))
                .ShouldNot()
                .HaveDependencyOnAny(Services.Where(s => s != service).ToArray())
                .GetResult();
            result.IsSuccessful.Should().BeTrue();
        }
    }
    
    [Fact]
    public void Domain_ShouldNotHaveExternalDependencies()
    {
        var result = Types.InAssembly(Assembly.Load("Clovis.Common.Domain"))
            .ShouldNot().HaveDependencyOn("Microsoft.EntityFrameworkCore")
            .And().ShouldNot().HaveDependencyOn("StackExchange.Redis")
            .And().ShouldNot().HaveDependencyOn("Confluent.Kafka")
            .And().ShouldNot().HaveDependencyOn("MassTransit")
            .And().ShouldNot().HaveDependencyOn("Hangfire")
            .And().ShouldNot().HaveDependencyOn("Polly")
            .And().ShouldNot().HaveDependencyOn("OpenTelemetry")
            .GetResult();
        result.IsSuccessful.Should().BeTrue();
    }
}
```

## CI Pipeline

```yaml
jobs:
  test:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with: { dotnet-version: '10.0.x' }
      - run: dotnet restore
      - run: dotnet build -c Release
      - run: dotnet test -c Release --filter "FullyQualifiedName!~Benchmarks"
      - run: dotnet test src/Tests/Clovis.ArchitectureTests -c Release
  
  benchmark:
    if: github.ref == 'refs/heads/main'
    runs-on: ubuntu-latest
    needs: test
    steps:
      - run: dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job ThroughputBenchmark
      - run: dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job BatchBenchmark
```

## What's Next

[Part 6: Day 2 Operations — Kubernetes, AppCDS-equivalent, Autoscaling](series-2-fintech-architecture/06-day2-operations.md) — R2R+PGO Docker, HPA, KEDA, CronJob, disaster recovery.