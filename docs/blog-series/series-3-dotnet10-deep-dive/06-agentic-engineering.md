---
title: "Part 6: Agentic Engineering — AI-Assisted Development in Production"
series: "Series 3: .NET 10 & ASP.NET Core 10 Deep Dive"
tags: [.net10, ai, copilot, architecture-tests, adr, code-review, productivity]
date: 2026-05-21
---

## TL;DR

Leverage GitHub Copilot, architecture tests, automated ADRs, and AI-powered code review to accelerate development while maintaining architectural integrity.

## GitHub Copilot — Beyond Autocomplete

### Prompt Engineering for Architecture

```csharp
// Prompt: "Create a MassTransit saga for EOD settlement with states Pending, Calculating, Reconciling, Completed, Failed"
// Copilot generates:
public class EodSettlementSaga : MassTransitStateMachine<EodSettlementState>
{
    public State Pending { get; }
    public State Calculating { get; }
    public State Reconciling { get; }
    public State Completed { get; }
    public State Failed { get; }

    public EodSettlementSaga()
    {
        InstanceState(x => x.CurrentState);
        
        Initially(
            When(Started)
                .Then(ctx => { ctx.Saga.TenantId = ctx.Message.TenantId; ... })
                .TransitionTo(Pending)
                .Send(new CalculateTotals { TenantId = ctx.Saga.TenantId }));
        
        During(Pending,
            When(Calculated)
                .Then(ctx => { ctx.Saga.TotalVolume = ctx.Message.TotalVolume; ... })
                .TransitionTo(Calculating)
                .Send(new Reconcile { ExpectedVolume = ctx.Saga.ExpectedVolume }));
        
        // ... rest generated
    }
}
```

### Copilot for Tests

```csharp
// Prompt: "Write xUnit test for KeysetStagingItemReader with checkpoint/restore"
// Copilot generates:
[Fact]
public async Task ReadChunkAsync_WithCheckpoint_RestoresPosition()
{
    // Arrange
    var partition = new BatchPartition("exec-1", 0, "key", 1, 1000, 100);
    var reader = new KeysetStagingItemReader<BulkTransactionItem>(_dbContext, partition, 
        json => JsonSerializer.Deserialize<BulkTransactionItem>(json)!, _logger);
    
    // Act - Read first chunk
    var chunk1 = await reader.ReadChunkAsync();
    var checkpoint = reader.GetCheckpoint();
    
    // Act - Create new reader, restore checkpoint
    var reader2 = new KeysetStagingItemReader<BulkTransactionItem>(_dbContext, partition,
        json => JsonSerializer.Deserialize<BulkTransactionItem>(json)!, _logger);
    reader2.RestoreCheckpoint(checkpoint);
    
    // Act - Read next chunk
    var chunk2 = await reader2.ReadChunkAsync();
    
    // Assert
    chunk1.Should().NotBeEmpty();
    chunk2.Should().NotBeEmpty();
    chunk2.First().SequenceNumber.Should().Be(chunk1.Last().SequenceNumber + 1);
}
```

## Architecture Tests as AI Guardrails

```csharp
public class ArchitectureRules
{
    // Prevents AI from accidentally creating circular dependencies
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
    
    // Prevents AI from adding infrastructure to domain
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
    
    // Ensures AI uses records for DTOs
    [Fact]
    public void Domain_ShouldOnlyContainRecordsAndEnums()
    {
        var result = Types.InAssembly(Assembly.Load("Clovis.Common.Domain"))
            .Should().BeRecords().Or().BeEnums().Or().BeInterfaces().Or().BeStaticClasses()
            .GetResult();
        result.IsSuccessful.Should().BeTrue();
    }
}
```

## Automated ADR Generation

```bash
#!/bin/bash
# generate-adr.sh - Auto-generate ADR from commit message

COMMIT_MSG=$(git log -1 --pretty=%B)
ADR_NUM=$(printf "%03d" $(($(ls docs/adr/*.md | wc -l) + 1)))
TITLE=$(echo "$COMMIT_MSG" | head -1 | sed 's/^[a-z]*: //')
DATE=$(date +%Y-%m-%d)

cat > "docs/adr/${ADR_NUM}-$(echo $TITLE | tr ' ' '-' | tr '[:upper:]' '[:lower:]').md" <<EOF
# ADR ${ADR_NUM}: ${TITLE}

**Status**: Proposed
**Date**: ${DATE}
**Deciders**: AI-Assisted

## Context
$(git log -1 --pretty=%B | tail -n +3)

## Decision
$(echo "$COMMIT_MSG" | head -1)

## Consequences
- TBD

## Alternatives Considered
- TBD
EOF
```

## AI-Powered Code Review

```yaml
# .github/workflows/ai-review.yml
name: AI Code Review

on:
  pull_request:
    types: [opened, synchronize]

jobs:
  ai-review:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
        with:
          fetch-depth: 0
      
      - name: AI Code Review
        uses: github/ai-code-review@v1
        with:
          github-token: ${{ secrets.GITHUB_TOKEN }}
          model: gpt-4
          prompt: |
            Review this PR for:
            1. Architectural compliance (NetArchTest rules)
            2. Performance implications (allocations, async patterns)
            3. Security issues (secrets, injection, auth)
            4. Observability (metrics, traces, logs)
            5. Resilience (timeouts, retries, circuit breakers)
            6. Test coverage (unit, integration, chaos)
            
            Reference the architecture rules in src/Tests/Clovis.ArchitectureTests/
            and the ADRs in docs/adr/
            
            Provide specific, actionable feedback with code references.
```

## Copilot Workspace Commands

```bash
# In VS Code Copilot Chat:

# @workspace "Create a new risk check for geolocation anomaly detection"
# @workspace "Add OpenTelemetry metrics to the batch processor"
# @workspace "Refactor the outbox publisher to use IAsyncEnumerable"
# @workspace "Generate k6 load test script for the checkout flow"
# @workspace "Create PlantUML sequence diagram for the settlement flow"
```

## Architecture Decision Automation

```csharp
// ArchitectureDecisionAttribute for auto-documentation
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public class ArchitectureDecisionAttribute : Attribute
{
    public string ADR { get; }
    public string Rationale { get; }
    
    public ArchitectureDecisionAttribute(string adr, string rationale)
    {
        ADR = adr;
        Rationale = rationale;
    }
}

// Usage
[ArchitectureDecision("ADR-001", "MassTransit for event-driven, Hangfire for cron")]
public class BatchJobOrchestrationService { ... }

[ArchitectureDecision("ADR-005", "Two-tier cache with Pub/Sub invalidation")]
public class TwoTierNearCache<TKey, TValue> { ... }
```

## CI Integration

```yaml
# .github/workflows/architecture.yml
- name: Verify Architecture
  run: |
    dotnet test src/Tests/Clovis.ArchitectureTests -c Release
    
- name: Check ADR Coverage
  run: |
    # Ensure all public APIs have ADR references
    dotnet run --project tools/AdrCoverageChecker
    
- name: AI Code Review
  uses: github/ai-code-review@v1
  if: github.event_name == 'pull_request'
```

## Metrics: AI-Assisted Development Impact

| Metric | Before AI | After AI | Improvement |
|--------|-----------|----------|-------------|
| **Boilerplate Time** | 40% | 10% | **75% reduction** |
| **Architecture Violations** | 5/PR | 0/PR | **100% caught** |
| **Test Coverage** | 65% | 87% | **34% increase** |
| **ADR Creation** | Manual | Auto | **Instant** |
| **Code Review Time** | 45 min | 15 min | **67% faster** |

## What's Next

[Series 4: Performance Engineering & JVM/.NET Profiling Lab](series-4-performance-lab/02-littles-law-usl.md) — Queueing theory for capacity planning.