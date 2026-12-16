namespace Clovis.Observability;

using Clovis.Common.Domain;
using Clovis.Observability.Logging;
using Clovis.Observability.Middleware;
using Clovis.Observability.Resilience;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using System.Diagnostics;

/// <summary>
/// Extension methods for registering Clovis observability services.
/// </summary>
public static class ClovisObservabilityExtensions
{
    public static IServiceCollection AddClovisObservability(
        this IServiceCollection services,
        IConfiguration configuration,
        string serviceName)
    {
        services.Configure<ClovisObservabilityOptions>(options =>
        {
            configuration.Bind(ClovisObservabilityOptions.SectionName, options);
            options.ServiceName = serviceName;
        });

        services.AddHttpContextAccessor();
        services.AddTransient<CorrelationMiddleware>();
        services.AddTransient<CorrelationPropagationHandler>();

        services.AddProblemDetails(options =>
        {
            options.CustomizeProblemDetails = ctx =>
            {
                ctx.ProblemDetails.Extensions["correlationId"] = ctx.HttpContext.TraceIdentifier;
                ctx.ProblemDetails.Extensions["traceId"] = Activity.Current?.TraceId.ToString();
            };
        });
        services.AddExceptionHandler<GlobalProblemDetailsExceptionHandler>();

        services.AddClovisResilience(configuration);

        services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName))
            .WithTracing(tracing =>
            {
                tracing
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddSource(ActivitySourceProvider.Source.Name)
                    .AddOtlpExporter(o =>
                    {
                        var opts = configuration.GetSection(ClovisObservabilityOptions.SectionName).Get<ClovisObservabilityOptions>()!;
                        o.Endpoint = new Uri(opts.OtlpEndpoint);
                    });
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation()
                    .AddMeter("Clovis.Resilience")
                    .AddMeter("Clovis.Caching")
                    .AddMeter("Clovis.Outbox")
                    .AddOtlpExporter(o =>
                    {
                        var opts = configuration.GetSection(ClovisObservabilityOptions.SectionName).Get<ClovisObservabilityOptions>()!;
                        o.Endpoint = new Uri(opts.OtlpEndpoint);
                    });

                if (configuration.GetValue<bool>($"{ClovisObservabilityOptions.SectionName}:EnablePrometheusMetrics"))
                {
                    metrics.AddPrometheusExporter();
                }
            });

        services.AddHealthChecks();

        return services;
    }

    public static IApplicationBuilder UseClovisObservability(this IApplicationBuilder app)
    {
        app.UseExceptionHandler();
        app.UseMiddleware<CorrelationMiddleware>();
        app.UseSerilogRequestLogging(options =>
        {
            options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
            {
                var context = RequestContextHolder.Current;
                diagnosticContext.Set("CorrelationId", context.CorrelationId);
                diagnosticContext.Set("TenantId", context.TenantId);
                if (context.IdempotencyKey.HasValue)
                    diagnosticContext.Set("IdempotencyKey", context.IdempotencyKey.Value.Value);
            };
        });

        if (app.ApplicationServices.GetService<IConfiguration>()?.GetValue<bool>($"{ClovisObservabilityOptions.SectionName}:EnablePrometheusMetrics") == true)
        {
            // Prometheus scraping endpoint is configured via AddPrometheusExporter in AddClovisObservability.
        }

        return app;
    }

    public static IHostBuilder UseClovisSerilog(this IHostBuilder hostBuilder)
    {
        return hostBuilder.UseSerilog((context, services, configuration) =>
        {
            configuration
                .ReadFrom.Configuration(context.Configuration)
                .ReadFrom.Services(services)
                .WithClovisDefaults(services.GetRequiredService<IOptions<ClovisObservabilityOptions>>());
        });
    }
}