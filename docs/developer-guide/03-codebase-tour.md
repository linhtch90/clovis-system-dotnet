# 03 — .NET 10 & ASP.NET Core 10 Codebase Tour

## Key .NET 10 Features Used

| Feature | Usage | Location |
|---------|-------|----------|
| **Records** | Immutable DTOs (`TransactionCommand`, `RiskDecision`) | `Clovis.Common.Domain` |
| **Sealed Hierarchies** | `RiskDecision.Approved/ManualReviewRequired/Rejected` | `Clovis.Common.Domain` |
| **AsyncLocal<T>** | `RequestContextHolder` for correlation flow | `Clovis.Common.Domain` |
| **Channel<T>** | `MicroBatchProcessor` backpressure & batching | `Clovis.StreamProcessor` |
| **Structured Concurrency** | `StructuredTaskScope.RunAllAsync` with deadline | `Clovis.RiskEngine` |
| **Primary Constructors** | Controllers, Services | All services |
| **Collection Expressions** | `[]` for arrays/lists | Throughout |
| **Required Members** | DTO validation | Domain records |
| **Interceptors** | EF Core compiled model optimization | `Clovis.LedgerService`, `Clovis.BatchProcessor` |

## ASP.NET Core 10 Patterns

### Classic Controllers
```csharp
[ApiController]
[Route("api/v1")]
[Produces("application/json")]
public sealed class TransactionsController : ControllerBase
{
    [HttpPost("transactions")]
    [ProducesResponseType(typeof(TransactionReceipt), 202)]
    [ProducesResponseType(typeof(TransactionReceipt), 200)]
    [ProducesResponseType(typeof(ProblemDetails), 409)]
    public async Task<ActionResult<TransactionReceipt>> Submit(
        [FromBody] TransactionCommand command,
        CancellationToken ct = default) { ... }
}
```

### Correlation Middleware

![Correlation Context Flow — AsyncLocal Request Context](../../diagrams/correlation-context-flow.svg)

```csharp
public sealed class CorrelationMiddleware
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        var correlationId = ctx.Request.Headers["X-Correlation-Id"]...;
        RequestContextHolder.Set(new RequestContext(correlationId, tenantId, ...));
        ctx.Response.Headers["X-Correlation-Id"] = correlationId;
        await _next(ctx);
        RequestContextHolder.Clear();
    }
}
```

**Why `AsyncLocal<T>` instead of `HttpContext`?** — Works in background jobs, batch processors, console apps where no `HttpContext` exists.

### RFC 9457 ProblemDetails
```csharp
app.UseExceptionHandler();
app.MapProblemDetails(); // Auto-converts exceptions
```

### Polly Resilience (Standard Handler)
```csharp
builder.Services.AddHttpClient("risk-engine")
    .AddStandardResilienceHandler(o =>
    {
        o.CircuitBreaker.FailureRatio = 0.5;
        o.TotalRequestTimeout.Timeout = TimeSpan.FromMilliseconds(25);
        o.Retry.MaxRetryAttempts = 3;
    });
```

## EF Core 10 Patterns

### Compiled Models (AOT-Ready)
```csharp
protected override void OnConfiguring(DbContextOptionsBuilder o)
    => o.UseModel(LedgerDbContextModel.Instance); // Generated at build
```

### Hot Path: Bypass Change Tracker
```csharp
await db.Database.ExecuteSqlRawAsync(
    "UPDATE account_balances SET version = version + 1, amount = amount + @amt WHERE account_id = @id AND version = @ver",
    new { amt, id, ver });
```

### Optimistic Locking
```csharp
[Timestamp]
public byte[]? Version { get; set; } // Concurrency token
```

## MassTransit Patterns

### Transactional Outbox (EF Core)
```csharp
services.AddMassTransit(x =>
{
    x.AddEntityFrameworkOutbox<OutboxDbContext>(o => o.UsePostgreSql());
    x.UsingInMemory((ctx, cfg) => cfg.ConfigureEndpoints(ctx));
});
```

### Saga State Machine
```csharp
public class EodSettlementSaga : MassTransitStateMachine<EodSettlementState>
{
    public State Pending { get; }
    public State Calculating { get; }
    public State Completed { get; }

    public EodSettlementSaga()
    {
        InstanceState(x => x.CurrentState);
        Initially(When(Started).Then(...).TransitionTo(Pending));
        During(Pending, When(Calculated).Then(...).TransitionTo(Calculating));
        // ...
    }
}
```

## Performance Primitives

### StructuredTaskScope (Deadline Cancellation)
```csharp
public static async Task<T[]> RunAllAsync<T>(
    IEnumerable<Func<CancellationToken, Task<T>>> tasks,
    TimeSpan deadline,
    CancellationToken external = default)
{
    using var cts = CancellationTokenSource.CreateLinkedTokenSource(external);
    cts.CancelAfter(deadline);
    return await Task.WhenAll(tasks.Select(f => f(cts.Token)));
}
```

### Micro-Batch Processor (Channel<T>)
```csharp
var channel = Channel.CreateBounded<T>(new BoundedChannelOptions(capacity)
{
    FullMode = BoundedChannelFullMode.Wait,
    SingleReader = false, SingleWriter = false
});

// Producer: await channel.Writer.WriteAsync(item);
// Consumer: while (await channel.Reader.WaitToReadAsync()) { var batch = ReadBatch(); await Process(batch); }
```

### Two-Tier Near-Cache
```csharp
public async Task<T> GetOrAddAsync(TKey key, Func<Task<T>> factory)
{
    if (_l1.TryGet(key, out var v)) return v;           // L1 hit
    var lazy = _inFlight.GetOrAdd(key, _ => new Lazy(factory));
    var result = await lazy.Value;                       // Single-flight
    _l1.Set(key, result); _l2.Set(key, result);         // Populate both
    return result;
}
```

## Observability Stack

| Component | Library | Purpose |
|-----------|---------|---------|
| **Metrics** | OpenTelemetry + Prometheus | `clovis.resilience.*`, `clovis.cache.*` |
| **Traces** | OpenTelemetry OTLP | W3C traceparent, baggage |
| **Logs** | Serilog + OTel | Structured JSON, correlation enrichment |
| **Health** | `Microsoft.Extensions.Diagnostics.HealthChecks` | `/health`, liveness/readiness |

## Build Configuration (Directory.Build.props)
```xml
<TargetFramework>net10.0</TargetFramework>
<EnablePreviewFeatures>true</EnablePreviewFeatures>
<LangVersion>preview</LangVersion>
<TreatWarningsAsErrors>true</TreatWarningsAsErrors>
<GenerateDocumentationFile>true</GenerateDocumentationFile>
```