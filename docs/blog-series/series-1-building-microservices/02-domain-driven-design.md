---
title: "Part 2: Domain-Driven Design — Records, Sealed Hierarchies, AsyncLocal Context"
series: "Series 1: Building .NET Microservices from Scratch"
tags: [.net10, ddd, records, sealed-hierarchies, asynclocal]
date: 2026-01-22
---

## TL;DR

Build a shared domain library (`Clovis.Common.Domain`) using C# records for immutable DTOs, sealed hierarchies for discriminated unions (`RiskDecision`), and `AsyncLocal<T>` for ambient correlation context propagation.

## Why a Separate Domain Library?

- **Zero infrastructure dependencies** — No EF Core, Redis, Kafka, MassTransit
- **Pure C#** — Records, enums, interfaces, static classes only
- **Shared contracts** — Used by all 7 services + tests
- **Architecture test enforced** — NetArchTest validates no external deps

## Records for Immutable DTOs

```csharp
public sealed record TransactionCommand(
    string AccountId,
    string CounterpartyId,
    decimal Amount,
    string Currency,
    string Region,
    string DeviceFingerprint,
    IReadOnlyDictionary<string, string>? Metadata = null);

public sealed record TransactionReceipt(
    string TransactionId,
    string CorrelationId,
    string TenantId,
    string AccountId,
    decimal Amount,
    string Currency,
    TransactionStatus Status,
    double RiskScore,
    bool IdempotentReplay,
    long ProcessingMillis,
    DateTimeOffset ProcessedAt);
```

**Benefits:**
- Immutable by default
- Value equality (structural comparison)
- `with` expressions for updates
- Built-in `ToString()`, `GetHashCode()`, `==`

## Sealed Hierarchies for Discriminated Unions

```csharp
public abstract record RiskDecision
{
    public sealed record Approved(double Score, IReadOnlyList<string> Factors) : RiskDecision;
    public sealed record ManualReviewRequired(double Score, IReadOnlyList<string> Reasons) : RiskDecision;
    public sealed record Rejected(double Score, IReadOnlyList<string> Reasons) : RiskDecision;
}
```

**Usage with Pattern Matching:**
```csharp
return decision switch
{
    RiskDecision.Approved approved => HandleApproved(approved),
    RiskDecision.ManualReviewRequired manual => HandleManual(manual),
    RiskDecision.Rejected rejected => HandleRejected(rejected),
    _ => throw new InvalidOperationException()
};
```

**Why not `enum`?** — Enums can't carry payload (score, factors). Sealed records give you exhaustiveness checking + data.

## AsyncLocal<T> for Ambient Context

```csharp
public static class RequestContextHolder
{
    private static readonly AsyncLocal<RequestContext?> _current = new();

    public static RequestContext Current => _current.Value ?? RequestContext.Empty;

    public static void Set(RequestContext context) => _current.Value = context;

    public static void Clear() => _current.Value = null;

    public static T Run<T>(RequestContext context, Func<T> action)
    {
        var previous = _current.Value;
        _current.Value = context;
        try { return action(); }
        finally { _current.Value = previous; }
    }

    public static async Task<T> RunAsync<T>(RequestContext context, Func<Task<T>> action)
    {
        var previous = _current.Value;
        _current.Value = context;
        try { return await action(); }
        finally { _current.Value = previous; }
    }
}
```

**Flow:**

![Correlation Context Flow — AsyncLocal Request Context](../../diagrams/correlation-context-flow.svg)

The `CorrelationMiddleware` extracts correlation headers from the HTTP request and stores them in `RequestContextHolder` via `AsyncLocal<RequestContext>`. All downstream services (RiskEngine, LedgerService, OutboxPublisher) read the current context from the holder.

**Why not `HttpContext`?** — Works in background jobs, batch processors, console apps where no `HttpContext` exists.

## Correlation Context Record

```csharp
public sealed record RequestContext(
    string CorrelationId,
    string TenantId,
    IdempotencyKey? IdempotencyKey = null,
    string? UserId = null)
{
    public static RequestContext Empty => new(string.Empty, string.Empty);
}

public readonly record struct IdempotencyKey(string Value)
{
    public static implicit operator string(IdempotencyKey key) => key.Value;
    public static implicit operator IdempotencyKey(string value) => new(value);
}
```

## Architecture Test Enforcement

```csharp
[Fact]
public void Domain_ShouldNotHaveExternalDependencies()
{
    var domainAssembly = Assembly.Load("Clovis.Common.Domain");
    var result = Types.InAssembly(domainAssembly)
        .ShouldNot()
        .HaveDependencyOn("Microsoft.EntityFrameworkCore")
        .And().ShouldNot().HaveDependencyOn("StackExchange.Redis")
        .And().ShouldNot().HaveDependencyOn("Confluent.Kafka")
        .And().ShouldNot().HaveDependencyOn("MassTransit")
        .And().ShouldNot().HaveDependencyOn("Hangfire")
        .And().ShouldNot().HaveDependencyOn("Polly")
        .And().ShouldNot().HaveDependencyOn("OpenTelemetry")
        .GetResult();

    result.IsSuccessful.Should().BeTrue();
}
```

## What's Next

[Part 3: Observability First — Correlation, RFC 9457, OpenTelemetry, Serilog](series-1-building-microservices/03-observability-first.md) — Building the observability platform with correlation middleware, RFC 9457 ProblemDetails, and OpenTelemetry/Serilog integration.