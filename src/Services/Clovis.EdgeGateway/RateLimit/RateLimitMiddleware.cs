namespace Clovis.EdgeGateway.RateLimit;

using Clovis.Common.Domain;
using Clovis.EdgeGateway.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using System.Diagnostics;

/// <summary>
/// Middleware that enforces per-tenant rate limits using Redis token bucket.
/// </summary>
public sealed class RateLimitMiddleware
{
    private readonly RequestDelegate _next;
    private readonly RedisTokenBucketRateLimiter _rateLimiter;
    private readonly RateLimitOptions _options;
    private readonly ILogger<RateLimitMiddleware> _logger;

    public RateLimitMiddleware(
        RequestDelegate next,
        RedisTokenBucketRateLimiter rateLimiter,
        IOptions<RateLimitOptions> options,
        ILogger<RateLimitMiddleware> logger)
    {
        _next = next;
        _rateLimiter = rateLimiter;
        _options = options.Value;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!_options.Enabled)
        {
            await _next(context);
            return;
        }

        var tenantId = context.Request.Headers["X-Tenant-Id"].FirstOrDefault() ?? "anonymous";
        var correlationId = RequestContextHolder.Current.CorrelationId;

        var result = await _rateLimiter.TryConsumeAsync(tenantId);

        if (_options.EnableHeaders)
        {
            context.Response.Headers["X-RateLimit-Limit"] = _options.DefaultPermitLimit.ToString();
            context.Response.Headers["X-RateLimit-Remaining"] = Math.Max(0, result.RemainingTokens).ToString();
            context.Response.Headers["X-RateLimit-Reset"] = DateTimeOffset.UtcNow.AddSeconds(result.RetryAfterSeconds > 0 ? result.RetryAfterSeconds : 60).ToUnixTimeSeconds().ToString();
        }

        if (!result.Allowed)
        {
            _logger.LogWarning(
                "Rate limit exceeded: TenantId={TenantId} CorrelationId={CorrelationId} Remaining={Remaining} RetryAfter={RetryAfter}",
                tenantId, correlationId, result.RemainingTokens, result.RetryAfterSeconds);

            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.ContentType = "application/problem+json";

            var problem = new
            {
                type = "https://tools.ietf.org/html/rfc9110#section-15.5.4",
                title = "Too Many Requests",
                status = StatusCodes.Status429TooManyRequests,
                detail = $"Rate limit exceeded for tenant '{tenantId}'. Retry after {result.RetryAfterSeconds} seconds.",
                instance = context.Request.Path,
                correlationId,
                tenantId,
                retryAfter = result.RetryAfterSeconds
            };

            await context.Response.WriteAsJsonAsync(problem);
            return;
        }

        await _next(context);
    }
}