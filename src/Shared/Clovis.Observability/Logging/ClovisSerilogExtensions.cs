namespace Clovis.Observability.Logging;

using Clovis.Observability;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Configuration;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Custom log event enricher that adds correlation context from AsyncLocal.
/// </summary>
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

        if (!string.IsNullOrEmpty(context.UserId))
            logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("UserId", context.UserId));
    }
}

/// <summary>
/// Extension methods for configuring Serilog with Clovis defaults.
/// </summary>
public static class ClovisSerilogExtensions
{
    public static LoggerConfiguration WithClovisDefaults(
        this LoggerConfiguration configuration,
        IOptions<ClovisObservabilityOptions> options)
    {
        var opts = options.Value;

        return configuration
            .Enrich.With<CorrelationEnricher>()
            .Enrich.FromLogContext()
            .Enrich.WithMachineName()
            .Enrich.WithThreadId()
            .Enrich.WithProcessId()
            .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss.fff} {Level:u3}] {CorrelationId} {TenantId} {Message:lj}{NewLine}{Exception}")
            .WriteTo.OpenTelemetry(otlp =>
            {
                otlp.Endpoint = opts.OtlpEndpoint;
                otlp.Protocol = Serilog.Sinks.OpenTelemetry.OtlpProtocol.Grpc;
                otlp.ResourceAttributes = new Dictionary<string, object>
                {
                    ["service.name"] = opts.ServiceName,
                    ["service.version"] = "1.0.0"
                };
            });
    }
}