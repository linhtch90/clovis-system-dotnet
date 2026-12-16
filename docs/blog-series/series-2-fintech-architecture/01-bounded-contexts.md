---
title: "Part 1: Bounded Contexts & Monorepo Governance"
series: "Series 2: Cloud-Native Financial Platform Architecture"
tags: [.net10, ddd, bounded-contexts, monorepo, netarchtest]
date: 2026-03-12
---

## TL;DR

Define 7 bounded contexts for a financial platform, enforce monorepo governance with NetArchTest, and establish service boundaries that prevent coupling.

## Seven Bounded Contexts

| Service | Context | Ownership | Data |
|---------|---------|-----------|------|
| **EdgeGateway** | Edge/Ingress | Rate limiting, routing, auth | Tenant quotas, API keys |
| **IngestionService** | Transaction Orchestration | Idempotency, fast-path coordination | Idempotency keys, orchestration state |
| **RiskEngine** | Risk Intelligence | Parallel evaluation, rules, ML | Velocity counters, rule cache, models |
| **LedgerService** | System of Record | ACID balances, immutable ledger | Account balances, ledger entries |
| **StreamProcessor** | Event Streaming | Kafka→ClickHouse/ScyllaDB/Redis | Validated transactions, telemetry |
| **QueryService** | Read Models | CQRS OLAP + telemetry | Tenant summaries, daily telemetry |
| **BatchProcessor** | Batch & Settlement | Partitioned jobs, EOD reconciliation | Staging items, settlements, sagas |

## Monorepo Governance with NetArchTest

```csharp
[Fact]
public void Services_ShouldNotReferenceEachOtherDirectly()
{
    foreach (var service in Services)
    {
        var assembly = Assembly.Load(service);
        var result = Types.InAssembly(assembly)
            .ShouldNot()
            .HaveDependencyOnAny(Services.Where(s => s != service).ToArray())
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            $"Service {service} should not directly reference other services");
    }
}

[Fact]
public void SharedLibraries_ShouldNotReferenceServices()
{
    var result = Types.InAssemblies(SharedLibraries.Select(Assembly.Load).ToArray())
        .ShouldNot()
        .HaveDependencyOnAny(Services)
        .GetResult();

    result.IsSuccessful.Should().BeTrue("Shared libraries must not reference services");
}

[Fact]
public void Domain_ShouldOnlyContainRecordsAndEnums()
{
    var domainAssembly = Assembly.Load("Clovis.Common.Domain");
    var result = Types.InAssembly(domainAssembly)
        .Should().BeRecords().Or().BeEnums().Or().BeInterfaces().Or().BeStaticClasses()
        .GetResult();

    result.IsSuccessful.Should().BeTrue();
}
```

**CI Enforcement:**
```yaml
- name: Architecture Tests
  run: dotnet test src/Tests/Clovis.ArchitectureTests -c Release
```

## Service Communication Patterns

| Pattern | Use Case | Technology |
|---------|----------|------------|
| **Sync Request/Response** | Checkout orchestration | HTTP + Polly |
| **Async Event** | Transaction validation | Kafka + MassTransit |
| **Saga Orchestration** | EOD settlement | MassTransit State Machine |
| **Pub/Sub Invalidation** | Cache coherence | Redis Pub/Sub |
| **Scheduled Job** | EOD settlement | Hangfire Cron |

## Data Ownership Rules

1. **Each service owns its tables** — No cross-service DB access
2. **Events are contracts** — Schema registry for Kafka topics
3. **Outbox = source of truth** — No dual-write
4. **Read models are projections** — Eventual consistency by design

## What's Next

[Part 2: Latency Budgets — 15ms P99 Decomposition](series-2-fintech-architecture/02-latency-budgets.md) — Decomposing the 15ms P99 budget across rate limit, idempotency, risk, and ledger.