namespace Clovis.Observability.Middleware;

using Clovis.Common.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Diagnostics;

/// <summary>
/// Middleware that extracts correlation context from headers and populates AsyncLocal/Activity.
/// </summary>
public sealed class CorrelationMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ClovisObservabilityOptions _options;
    private readonly ILogger<CorrelationMiddleware> _logger;

    public CorrelationMiddleware(
        RequestDelegate next,
        IOptions<ClovisObservabilityOptions> options,
        ILogger<CorrelationMiddleware> logger)
    {
        _next = next;
        _options = options.Value;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var headers = _options.Headers;

        var correlationId = context.Request.Headers[headers.CorrelationId].FirstOrDefault()
            ?? Activity.Current?.Id
            ?? Guid.NewGuid().ToString("N")[..16];

        var tenantId = context.Request.Headers[headers.TenantId].FirstOrDefault() ?? "unknown";
        var idempotencyKeyHeader = context.Request.Headers[headers.IdempotencyKey].FirstOrDefault();
        var userId = context.Request.Headers[headers.UserId].FirstOrDefault();

        var requestContext = new RequestContext(
            CorrelationId: correlationId,
            TenantId: tenantId,
            IdempotencyKey: idempotencyKeyHeader is { Length: > 0 } ? new IdempotencyKey(idempotencyKeyHeader) : (IdempotencyKey?)null,
            UserId: userId);

        RequestContextHolder.Set(requestContext);

        context.Response.OnStarting(() =>
        {
            context.Response.Headers[headers.CorrelationId] = correlationId;
            return Task.CompletedTask;
        });

        using var activity = ActivitySourceProvider.Source.StartActivity("http.request", ActivityKind.Server);
        activity?.SetTag("http.correlation_id", correlationId);
        activity?.SetTag("http.tenant_id", tenantId);
        if (idempotencyKeyHeader is { Length: > 0 })
            activity?.SetTag("http.idempotency_key", idempotencyKeyHeader);

        _logger.LogInformation(
            "Request started: {Method} {Path} | CorrelationId: {CorrelationId} | TenantId: {TenantId}",
            context.Request.Method, context.Request.Path, correlationId, tenantId);

        try
        {
            await _next(context);
        }
        finally
        {
            RequestContextHolder.Clear();
        }
    }
}

/// <summary>
/// Activity source provider for Clovis.
/// </summary>
public static class ActivitySourceProvider
{
    public static readonly ActivitySource Source = new("Clovis", "1.0.0");
}