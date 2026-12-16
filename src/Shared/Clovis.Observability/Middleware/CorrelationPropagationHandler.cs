namespace Clovis.Observability.Middleware;

using Clovis.Common.Domain;
using Clovis.Observability;
using Microsoft.Extensions.Options;
using System.Net.Http;

/// <summary>
/// Delegating handler that propagates correlation headers to outbound HTTP requests.
/// </summary>
public sealed class CorrelationPropagationHandler : DelegatingHandler
{
    private readonly ClovisObservabilityOptions _options;

    public CorrelationPropagationHandler(IOptions<ClovisObservabilityOptions> options)
    {
        _options = options.Value;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var context = RequestContextHolder.Current;

        var headers = _options.Headers;

        if (!string.IsNullOrEmpty(context.CorrelationId))
            request.Headers.TryAddWithoutValidation(headers.CorrelationId, context.CorrelationId);

        if (!string.IsNullOrEmpty(context.TenantId))
            request.Headers.TryAddWithoutValidation(headers.TenantId, context.TenantId);

        if (context.IdempotencyKey.HasValue)
            request.Headers.TryAddWithoutValidation(headers.IdempotencyKey, context.IdempotencyKey.Value.Value);

        if (!string.IsNullOrEmpty(context.UserId))
            request.Headers.TryAddWithoutValidation(headers.UserId, context.UserId);

        return base.SendAsync(request, cancellationToken);
    }
}