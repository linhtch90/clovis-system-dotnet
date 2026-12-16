namespace Clovis.Observability.Resilience;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.Registry;
using Polly.Retry;
using Polly.Timeout;
using System.Diagnostics.Metrics;

/// <summary>
/// Registry of Polly resilience policies bound to Micrometer-compatible metrics.
/// </summary>
public sealed class ClovisResilienceRegistry : IDisposable
{
    private readonly Polly.Registry.ResiliencePipelineRegistry<string> _pipelineRegistry;
    private readonly Meter _meter;
    private readonly Counter<long> _circuitBreakerStateChanges;
    private readonly Counter<long> _timeouts;
    private readonly Counter<long> _retries;
    private bool _disposed;

    public ClovisResilienceRegistry(IOptions<ClovisResilienceOptions> options)
    {
        var opts = options.Value;

        _meter = new Meter("Clovis.Resilience");

        _circuitBreakerStateChanges = _meter.CreateCounter<long>(
            "clovis.resilience.circuit_breaker.state_changes",
            description: "Number of circuit breaker state transitions");

        _timeouts = _meter.CreateCounter<long>(
            "clovis.resilience.timeouts",
            description: "Number of timeout executions");

        _retries = _meter.CreateCounter<long>(
            "clovis.resilience.retries",
            description: "Number of retry attempts");

        _pipelineRegistry = new Polly.Registry.ResiliencePipelineRegistry<string>();
        _pipelineRegistry.GetOrAddPipeline("default", builder =>
        {
            if (opts.CircuitBreaker.Enabled)
            {
                builder.AddCircuitBreaker(new CircuitBreakerStrategyOptions
                {
                    FailureRatio = opts.CircuitBreaker.FailureRatio,
                    MinimumThroughput = opts.CircuitBreaker.MinimumThroughput,
                    SamplingDuration = opts.CircuitBreaker.SamplingDuration,
                    BreakDuration = opts.CircuitBreaker.BreakDuration,
                    OnOpened = args =>
                    {
                        _circuitBreakerStateChanges.Add(1, new KeyValuePair<string, object?>("state", "open"));
                        return default;
                    },
                    OnClosed = args =>
                    {
                        _circuitBreakerStateChanges.Add(1, new KeyValuePair<string, object?>("state", "closed"));
                        return default;
                    },
                    OnHalfOpened = args =>
                    {
                        _circuitBreakerStateChanges.Add(1, new KeyValuePair<string, object?>("state", "half_open"));
                        return default;
                    }
                });
            }

            if (opts.Timeout.Enabled)
            {
                builder.AddTimeout(new TimeoutStrategyOptions
                {
                    Timeout = opts.Timeout.DefaultTimeout,
                    OnTimeout = args =>
                    {
                        _timeouts.Add(1);
                        return default;
                    }
                });
            }

            if (opts.Retry.Enabled)
            {
                builder.AddRetry(new RetryStrategyOptions
                {
                    MaxRetryAttempts = opts.Retry.MaxRetries,
                    Delay = opts.Retry.BaseDelay,
                    BackoffType = DelayBackoffType.Exponential,
                    UseJitter = true,
                    MaxDelay = opts.Retry.MaxDelay,
                    OnRetry = args =>
                    {
                        _retries.Add(1, new KeyValuePair<string, object?>("attempt", args.AttemptNumber));
                        return default;
                    }
                });
            }
        });
    }

    /// <summary>
    /// Gets the underlying resilience pipeline registry.
    /// </summary>
    public Polly.Registry.ResiliencePipelineRegistry<string> PipelineRegistry => _pipelineRegistry;

    /// <summary>
    /// Gets the default resilience pipeline.
    /// </summary>
    public Polly.ResiliencePipeline DefaultPipeline => _pipelineRegistry.GetPipeline("default");

    /// <summary>
    /// Gets a named resilience pipeline.
    /// </summary>
    public Polly.ResiliencePipeline GetPipeline(string name) => _pipelineRegistry.GetPipeline(name);

    public void Dispose()
    {
        if (!_disposed)
        {
            _meter.Dispose();
            _disposed = true;
        }
    }
}

/// <summary>
/// Extension methods for registering Clovis resilience.
/// </summary>
public static class ClovisResilienceExtensions
{
    public static IServiceCollection AddClovisResilience(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ClovisResilienceOptions>(configuration.GetSection(ClovisResilienceOptions.SectionName));
        services.AddSingleton<ClovisResilienceRegistry>();
        services.AddSingleton<Polly.Registry.ResiliencePipelineRegistry<string>>(sp => sp.GetRequiredService<ClovisResilienceRegistry>().PipelineRegistry);
        services.AddHealthChecks().AddCheck<ResilienceHealthCheck>("resilience");
        return services;
    }
}

/// <summary>
/// Health check for resilience policies.
/// </summary>
public sealed class ResilienceHealthCheck : IHealthCheck
{
    private readonly ClovisResilienceRegistry _registry;

    public ResilienceHealthCheck(ClovisResilienceRegistry registry)
    {
        _registry = registry;
    }

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var pipeline = _registry.DefaultPipeline;
        return Task.FromResult(pipeline != null
            ? HealthCheckResult.Healthy("All resilience policies operational")
            : HealthCheckResult.Degraded("Resilience pipeline not available"));
    }
}