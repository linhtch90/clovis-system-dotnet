# 04 — Extending & Maintaining the Platform

This guide shows how to extend Clovis System: add new microservices, risk checks, batch jobs, and evolve the schema. All changes must pass the [architecture governance rules](05-system-design-adrs.md) enforced by NetArchTest.

## Contribution Workflow

![Contribution Workflow — How to Contribute to Clovis](../../diagrams/contribution-workflow.svg)

## Service Dependency Graph

Understand how services depend on each other before adding a new one:

![Service Dependency Graph](../../diagrams/service-dependency-graph.svg)

## Adding a New Microservice

### 1. Create Project Structure

```bash
mkdir -p src/Services/Clovis.NewService/{Controllers,Configuration,Services}
```

### 2. Project File (`Clovis.NewService.csproj`)

```xml
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <GenerateDocumentationFile>true</GenerateDocumentationFile>
  </PropertyGroup>

  <ItemGroup>
    <ProjectReference Include="..\..\Shared\Clovis.Common.Domain\Clovis.Common.Domain.csproj" />
    <ProjectReference Include="..\..\Shared\Clovis.Observability\Clovis.Observability.csproj" />
    <ProjectReference Include="..\..\Shared\Clovis.Caching\Clovis.Caching.csproj" />
    <ProjectReference Include="..\..\Shared\Clovis.Outbox\Clovis.Outbox.csproj" />
  </ItemGroup>
</Project>
```

**Rules:**
- All services inherit from `Directory.Build.props` (net10.0, nullable, warnings-as-errors, XML docs)
- Services must NOT reference each other directly (HTTP/MassTransit only)
- Services must NOT be referenced by shared libraries
- All public types must have XML documentation (`/// <summary>`)

### 3. Controller Template

```csharp
[ApiController]
[Route("api/v1")]
[Produces("application/json")]
public sealed class NewServiceController : ControllerBase
{
    [HttpGet("resource")]
    [ProducesResponseType(typeof(ResourceDto), 200)]
    [ProducesResponseType(typeof(ProblemDetails), 409)]
    public async Task<ActionResult<ResourceDto>> GetResource(CancellationToken ct)
    {
        // Implementation
    }
}
```

**Rules:**
- Controller must reside in `*.Controllers` namespace
- Controller class name must end with `Controller`
- Use classic controllers (`[ApiController]`), not Minimal APIs

### 4. Program.cs

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentVariables("CLOVIS_");

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApi();

builder.Services.AddClovisObservability(builder.Configuration, "clovis-new-service");
builder.Services.AddClovisCaching(builder.Configuration);
builder.Services.AddClovisOutbox(builder.Configuration);

var app = builder.Build();
if (app.Environment.IsDevelopment()) app.MapOpenApi();
app.UseClovisObservability();
app.MapControllers();
app.MapHealthChecks("/health");
app.Run();
```

### 5. Register in Solution

```bash
dotnet sln add src/Services/Clovis.NewService/Clovis.NewService.csproj
```

### 6. Update Architecture Tests

Add to `ArchitectureRules.cs`:

```csharp
private static readonly string[] Services = [..., "Clovis.NewService"];
```

### 7. Docker & Kubernetes

- Add service to `docker-compose.yml`
- Create `deploy/k8s/new-service-deployment.yaml`
- Add KEDA scaler if event-driven

---

## Adding a New Risk Check

The Risk Engine uses `StructuredTaskScope` for deadline-bounded parallel evaluation. To add a new check:

### 1. Create Check Method in `ParallelRiskEvaluationService`

```csharp
private Task<RiskCheckResult> CheckNewRuleAsync(
    RiskEvaluationRequest request,
    CancellationToken cancellationToken)
{
    // Implementation
    return Task.FromResult(new RiskCheckResult(...));
}
```

### 2. Register in `EvaluateAsync`

```csharp
if (_options.NewRule.Enabled)
{
    tasks.Add(ct => CheckNewRuleAsync(request, ct));
}
```

### 3. Add Configuration

```csharp
public sealed class NewRuleOptions
{
    public bool Enabled { get; init; } = true;
    // ... thresholds
}
```

---

## Adding a New Batch Job

The Batch Processor uses partitioned processing with keyset seek pagination. To add a new job:

### 1. Create Job Method in `BatchJobOrchestrationService`

```csharp
public async Task<BatchJobExecutionDto> LaunchNewJobAsync(
    BatchJobLaunchRequest request,
    CancellationToken cancellationToken = default)
{
    // Partition → Process → Write pattern
}
```

### 2. Register in Controller

```csharp
return request.JobName switch
{
    "newJob" => Ok(await _orchestration.LaunchNewJobAsync(request, ct)),
    // ...
};
```

### 3. Add Hangfire Schedule (if recurring)

```csharp
RecurringJob.AddOrUpdate<INewJob>(
    "new-job",
    job => job.ExecuteAsync(CancellationToken.None),
    "0 2 * * *"); // 02:00 UTC
```

---

## Schema Evolution Guidelines

### PostgreSQL (EF Core Migrations)

```bash
# Create migration
dotnet ef migrations add AddNewColumn --project src/Services/Clovis.LedgerService

# Apply
dotnet ef database update --project src/Services/Clovis.LedgerService
```

**Rules:**
- Never drop columns in use
- Add nullable columns first, backfill, then make required
- Use `ExecuteUpdateAsync` for hot-path schema changes

### ClickHouse (ALTER TABLE)

```sql
-- Add column
ALTER TABLE clovis.validated_transactions 
ADD COLUMN new_field String DEFAULT '';

-- Modify column (creates new version)
ALTER TABLE clovis.validated_transactions 
MODIFY COLUMN amount Decimal64(4);
```

### ScyllaDB (TWCS + ALTER)

```sql
-- Add column (non-breaking)
ALTER TABLE clovis.telemetry_by_tenant_day 
ADD new_field text;

-- TTL for cold data
ALTER TABLE clovis.telemetry_by_tenant_day 
WITH default_time_to_live = 2592000; -- 30 days
```

---

## Configuration Management

### Environment Variables (Priority)

```bash
# Override any config
Clovis__Observability__OtlpEndpoint=http://otel:4317
Clovis__RiskEngine__VelocityCheck__DefaultLimit=50000
```

### Secrets (Vault/SealedSecrets)

```yaml
# Kubernetes Secret
apiVersion: v1
kind: Secret
metadata:
  name: clovis-secrets
type: Opaque
stringData:
  POSTGRES_PASSWORD: "from-vault"
  KAFKA_SASL_PASSWORD: "from-vault"
```

### Feature Flags

```csharp
// appsettings.json
"FeatureFlags": {
  "NewRiskModel": true,
  "EnhancedBatchPartitioning": false
}

// Usage
if (featureFlags.NewRiskModel) { ... }
```

---

## Observability Checklist for New Services

- [ ] Add `UseClovisObservability()` in Program.cs
- [ ] Emit custom metrics via `Meter`
- [ ] Add health checks (`services.AddHealthChecks().AddCheck<...>()`)
- [ ] Configure correlation middleware
- [ ] Add distributed tracing (`ActivitySource`)
- [ ] Structured logging with Serilog
- [ ] Update Grafana dashboards
- [ ] Add Prometheus alerts

---

## Performance Review Checklist

- [ ] Benchmark new hot paths (`BenchmarkDotNet`)
- [ ] Profile allocations (`dotnet trace`)
- [ ] Check GC pressure (`GC.GetTotalMemory`)
- [ ] Verify no blocking calls in async paths
- [ ] Connection pooling configured (HTTP, DB, Redis)
- [ ] Caching strategy documented
- [ ] Load test with k6 before merge