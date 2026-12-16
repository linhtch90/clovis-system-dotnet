---
title: "Part 3: Observability First — Correlation, RFC 9457, OpenTelemetry, Serilog"
series: "Series 1: Building .NET Microservices from Scratch"
tags: [.net10, observability, opentelemetry, serilog, rfc9457, correlation]
date: 2026-01-29
---

## TL;DR

Build a production-grade observability platform (`Clovis.Observability`) with correlation middleware, RFC 9457 ProblemDetails, OpenTelemetry metrics/traces/logs, and Serilog structured logging — all in one reusable library.

## The Observability Stack

| Signal | Library | Export |
|--------|---------|--------|
| **Metrics** | OpenTelemetry .NET | Prometheus (`/metrics`) |
| **Traces** | OpenTelemetry .NET | OTLP → Tempo/Jaeger |
| **Logs** | Serilog + OTel Sink | Loki |
| **Health** | Microsoft.Extensions.Diagnostics.HealthChecks | `/health` |

## Correlation Middleware — The Foundation

```csharp
public sealed class CorrelationMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ClovisObservabilityOptions _options;
    private readonly ILogger<CorrelationMiddleware> _logger;

    public async Task InvokeAsync(HttpContext context)
    {
        var headers = _options.Headers;

        var correlationId = context.Request.Headers[headers.CorrelationId].FirstOrDefault()
            ?? Activity.Current?.Id
            ?? Guid.NewGuid().ToString("N")[..16];

        var tenantId = context.Request.Headers[headers.TenantId].FirstOrDefault() ?? "unknown";
        var idempotencyKey = context.Request.Headers[headers.IdempotencyKey].FirstOrDefault();
        var userId = context.Request.Headers[headers.UserId].FirstOrDefault();

        var requestContext = new RequestContext(
            CorrelationId: correlationId,
            TenantId: tenantId,
            IdempotencyKey: idempotencyKey is { Length: > 0 } ? new IdempotencyKey(idempotencyKey) : null,
            UserId: userId);

        RequestContextHolder.Set(requestContext);

        // Echo back for client debugging
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[headers.CorrelationId] = correlationId;
            return Task.CompletedTask;
        });

        using var activity = ActivitySourceProvider.Source.StartActivity("http.request", ActivityKind.Server);
        activity?.SetTag("http.correlation_id", correlationId);
        activity?.SetTag("http.tenant_id", tenantId);

        _logger.LogInformation(
            "Request started: {Method} {Path} | CorrelationId: {CorrelationId} | TenantId: {TenantId}",
            context.Request.Method, context.Request.Path, correlationId, tenantId);

        try { await _next(context); }
        finally { RequestContextHolder.Clear(); }
    }
}
```

**Headers extracted:**
- `X-Correlation-Id` → Trace correlation
- `X-Tenant-Id` → Multi-tenancy
- `Idempotency-Key` → Deduplication
- `X-User-Id` → User context

## RFC 9457 ProblemDetails — Standardized Errors

```csharp
public sealed class GlobalProblemDetailsExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken ct)
    {
        var correlationId = Activity.Current?.Id ?? httpContext.TraceIdentifier;
        var tenantId = httpContext.Request.Headers["X-Tenant-Id"].FirstOrDefault() ?? "unknown";

        var problemDetails = exception switch
        {
            ArgumentException => new ProblemDetails
            {
                Type = "https://tools.ietf.org/html/rfc9110#section-15.5.1",
                Title = "Invalid Request",
                Status = StatusCodes.Status400BadRequest,
                Detail = exception.Message
            },
            UnauthorizedAccessException => new ProblemDetails
            {
                Type = "https://tools.ietf.org/html/rfc9110#section-15.5.2",
                Title = "Unauthorized",
                Status = StatusCodes.Status401Unauthorized,
                Detail = "Authentication required"
            },
            KeyNotFoundException => new ProblemDetails
            {
                Type = "https://tools.ietf.org/html/rfc9110#section-15.5.5",
                Title = "Resource Not Found",
                Status = StatusCodes.Status404NotFound,
                Detail = exception.Message
            },
            InvalidOperationException invOp when invOp.Message.Contains("concurrency", StringComparison.OrdinalIgnoreCase) =>
                new ProblemDetails
                {
                    Type = "https://clovis.io/errors/concurrency-conflict",
                    Title = "Concurrency Conflict",
                    Status = StatusCodes.Status409Conflict,
                    Detail = "The resource was modified by another request. Please retry."
                },
            TimeoutException => new ProblemDetails
            {
                Type = "https://tools.ietf.org/html/rfc9110#section-15.5.4",
                Title = "Request Timeout",
                Status = StatusCodes.Status408RequestTimeout,
                Detail = "The request timed out. Please retry."
            },
            _ => new ProblemDetails
            {
                Type = "https://tools.ietf.org/html/rfc9110#section-15.6.1",
                Title = "Internal Server Error",
                Status = StatusCodes.Status500InternalServerError,
                Detail = "An unexpected error occurred. Please contact support."
            }
        };

        problemDetails.Extensions["correlationId"] = correlationId;
        problemDetails.Extensions["tenantId"] = tenantId;
        problemDetails.Extensions["traceId"] = Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier;

        httpContext.Response.StatusCode = problemDetails.Status.Value;
        httpContext.Response.ContentType = "application/problem+json";

        return await _problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problemDetails,
            Exception = exception
        });
    }
}
```

**Response Example (429):**
```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.4",
  "title": "Too Many Requests",
  "status": 429,
  "detail": "Rate limit exceeded for tenant 'tenant-acme'. Retry after 5 seconds.",
  "instance": "/api/v1/transactions",
  "correlationId": "a1b2c3d4",
  "tenantId": "tenant-acme",
  "retryAfter": 5
}
```

## OpenTelemetry + Serilog Integration

```csharp
public static class ClovisSerilogExtensions
{
    public static LoggerConfiguration WithClovisDefaults(
        this LoggerConfiguration configuration,
        IOptions<ClovisObservabilityOptions> options)
    {
        var opts = options.Value;

        return configuration
            .Enrich.With<CorrelationEnricher>()  // Adds CorrelationId, TenantId from AsyncLocal
            .Enrich.FromLogContext()
            .Enrich.WithMachineName()
            .Enrich.WithThreadId()
            .Enrich.WithProcessId()
            .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss.fff} {Level:u3}] {CorrelationId} {TenantId} {Message:lj}{NewLine}{Exception}")
            .WriteTo.OpenTelemetry(otlp =>
            {
                otlp.Endpoint = opts.OtlpEndpoint;
                otlp.Protocol = OtlpProtocol.Grpc;
                otlp.ResourceAttributes = new Dictionary<string, object>
                {
                    ["service.name"] = opts.ServiceName,
                    ["service.version"] = "1.0.0"
                };
            });
    }
}
```

**CorrelationEnricher:**
```csharp
public sealed class CorrelationEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        var context = RequestContextHolder.Current;
        if (!string.IsNullOrEmpty(context.CorrelationId))
            logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("CorrelationId", context.CorrelationId));
        if (!string.IsNullOrEmpty(context.TenantId))
            logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("TenantId", context.TenantId));
        if (context.IdempotencyKey.HasValue)
            logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("IdempotencyKey", context.IdempotencyKey.Value.Value));
    }
}
```

## Extension Method — One-Line Setup

```csharp
public static class ClovisObservabilityExtensions
{
    public static IServiceCollection AddClovisObservability(
        this IServiceCollection services,
        IConfiguration configuration,
        string serviceName)
    {
        services.Configure<ClovisObservabilityOptions>(o =>
        {
            configuration.Bind(ClovisObservabilityOptions.SectionName, o);
            o.ServiceName = serviceName;
        });

        services.AddHttpContextAccessor();
        services.AddTransient<CorrelationMiddleware>();
        services.AddTransient<CorrelationPropagationHandler>();

        services.AddProblemDetails();
        services.AddExceptionHandler<GlobalProblemDetailsExceptionHandler>();

        services.AddClovisResilience(configuration);

        services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName))
            .WithTracing(t => t
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddSource(ActivitySourceProvider.Source.Name)
                .AddOtlpExporter(o => o.Endpoint = new Uri(opts.OtlpEndpoint)))
            .WithMetrics(m => m
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter("Clovis.Resilience")
                .AddMeter("Clovis.Caching")
                .AddOtlpExporter(o => o.Endpoint = new Uri(opts.OtlpEndpoint)));

        if (opts.EnablePrometheusMetrics)
            metrics.AddPrometheusExporter();

        services.AddHealthChecks();
        return services;
    }

    public static IApplicationBuilder UseClovisObservability(this IApplicationBuilder app)
    {
        app.UseExceptionHandler();
        app.UseMiddleware<CorrelationMiddleware>();
        app.UseSerilogRequestLogging(o => o.EnrichDiagnosticContext = (dc, ctx) => {
            var c = RequestContextHolder.Current;
            dc.Set("CorrelationId", c.CorrelationId);
            dc.Set("TenantId", c.TenantId);
        });

        if (app.Configuration.GetValue<bool>("Clovis:Observability:EnablePrometheusMetrics"))
            app.MapPrometheusScrapingEndpoint();

        return app;
    }
}
```

**Usage in any service:**
```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddClovisObservability(builder.Configuration, "clovis-risk-engine");

var app = builder.Build();
app.UseClovisObservability();
app.MapControllers();
app.MapHealthChecks("/health");
app.Run();
```

## What's Next

[Part 4: Resilience Patterns — Polly Circuit Breaker, Bulkhead, Timeout, Retry](series-1-building-microservices/04-resilience-patterns.md) — Building the resilience platform with Polly v8 standard handlers, custom metrics, and chaos-ready configuration.