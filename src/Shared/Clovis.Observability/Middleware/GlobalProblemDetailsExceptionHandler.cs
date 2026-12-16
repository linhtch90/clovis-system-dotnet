namespace Clovis.Observability.Middleware;

using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

/// <summary>
/// Global exception handler that returns RFC 9457 ProblemDetails responses.
/// </summary>
public sealed class GlobalProblemDetailsExceptionHandler : IExceptionHandler
{
    private readonly ILogger<GlobalProblemDetailsExceptionHandler> _logger;
    private readonly IProblemDetailsService _problemDetailsService;

    public GlobalProblemDetailsExceptionHandler(
        ILogger<GlobalProblemDetailsExceptionHandler> logger,
        IProblemDetailsService problemDetailsService)
    {
        _logger = logger;
        _problemDetailsService = problemDetailsService;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var correlationId = Activity.Current?.Id ?? httpContext.TraceIdentifier;
        var tenantId = httpContext.Request.Headers["X-Tenant-Id"].FirstOrDefault() ?? "unknown";

        _logger.LogError(exception,
            "Unhandled exception: {ExceptionType} | CorrelationId: {CorrelationId} | TenantId: {TenantId} | Path: {Path}",
            exception.GetType().Name, correlationId, tenantId, httpContext.Request.Path);

        var problemDetails = exception switch
        {
            ArgumentException => new ProblemDetails
            {
                Type = "https://tools.ietf.org/html/rfc9110#section-15.5.1",
                Title = "Invalid Request",
                Status = StatusCodes.Status400BadRequest,
                Detail = exception.Message,
                Instance = httpContext.Request.Path
            },
            UnauthorizedAccessException => new ProblemDetails
            {
                Type = "https://tools.ietf.org/html/rfc9110#section-15.5.2",
                Title = "Unauthorized",
                Status = StatusCodes.Status401Unauthorized,
                Detail = "Authentication required",
                Instance = httpContext.Request.Path
            },
            KeyNotFoundException => new ProblemDetails
            {
                Type = "https://tools.ietf.org/html/rfc9110#section-15.5.5",
                Title = "Resource Not Found",
                Status = StatusCodes.Status404NotFound,
                Detail = exception.Message,
                Instance = httpContext.Request.Path
            },
            InvalidOperationException invOp when invOp.Message.Contains("concurrency", StringComparison.OrdinalIgnoreCase) =>
                new ProblemDetails
                {
                    Type = "https://clovis.io/errors/concurrency-conflict",
                    Title = "Concurrency Conflict",
                    Status = StatusCodes.Status409Conflict,
                    Detail = "The resource was modified by another request. Please retry.",
                    Instance = httpContext.Request.Path
                },
            TimeoutException => new ProblemDetails
            {
                Type = "https://tools.ietf.org/html/rfc9110#section-15.5.4",
                Title = "Request Timeout",
                Status = StatusCodes.Status408RequestTimeout,
                Detail = "The request timed out. Please retry.",
                Instance = httpContext.Request.Path
            },
            _ => new ProblemDetails
            {
                Type = "https://tools.ietf.org/html/rfc9110#section-15.6.1",
                Title = "Internal Server Error",
                Status = StatusCodes.Status500InternalServerError,
                Detail = "An unexpected error occurred. Please contact support.",
                Instance = httpContext.Request.Path
            }
        };

        problemDetails.Extensions["correlationId"] = correlationId;
        problemDetails.Extensions["tenantId"] = tenantId;
        problemDetails.Extensions["traceId"] = Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier;

        httpContext.Response.StatusCode = problemDetails.Status ?? StatusCodes.Status500InternalServerError;
        httpContext.Response.ContentType = "application/problem+json";

        return await _problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problemDetails,
            Exception = exception
        });
    }
}