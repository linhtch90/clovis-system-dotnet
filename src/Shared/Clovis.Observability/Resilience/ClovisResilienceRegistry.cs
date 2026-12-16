namespace Clovis.Observability.Resilience;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using System.Diagnostics.Metrics;

/// <summary>
/// Registry of Polly resilience policies bound to Micrometer-compatible metrics.
/// </summary>
public sealed class ClovisResilienceRegistry : IDisposable
{
    private readonly Polly.ResiliencePipelineProvider<string> _pipelineProvider;
    private readonly Meter _meter;
    private readonly Counter<long> _circuitBreakerStateChanges;
    private readonly Counter<long> _bulkheadRejections;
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

        _bulkheadRejections = _meter.CreateCounter<long>(
            "clovis.resilience.bulkhead.rejections",
            description: "Number of bulkhead rejections");

        _timeouts = _meter.CreateCounter<long>(
            "clovis.resilience.timeouts",
            description: "Number of timeout executions");

        _retries = _meter.CreateCounter<long>(
            "clovis.resilience.retries",
            description: "Number of retry attempts");

        var builder = new ResiliencePipelineBuilder();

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

        if (opts.Bulkhead.Enabled)
        {
            builder.AddConcurrencyLimiter(new ConcurrencyLimiterStrategyOptions
            {
                PermitLimit = opts.Bulkhead.MaxParallelism,
                QueueLimit = opts.Bulkhead.MaxQueuingActions,
                OnRejected = args =>
                {
                    _bulkheadRejections.Add(1);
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

        _pipelineProvider = new Polly.ResiliencePipelineProvider<string>(new[]
        {
            new KeyValuePair<string, Polly.ResiliencePipeline>("default", builder.Build())
        });
    }

    /// <summary>
    /// Gets the default resilience pipeline.
    /// </summary>
    public Polly.ResiliencePipeline DefaultPipeline => _pipelineProvider.GetPipeline("default");

    /// <summary>
    /// Gets a named resilience pipeline.
    /// </summary>
    public Polly.ResiliencePipeline GetPipeline(string name) => _pipelineProvider.GetPipeline(name);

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
        services.AddSingleton<Polly.ResiliencePipelineProvider<string>>(sp => sp.GetRequiredService<ClovisResilienceRegistry>());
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
        var state = pipeline.GetState<CircuitBreakerState>();

        return Task.FromResult(state switch
        {
            CircuitBreakerState.Open => HealthCheckResult.Degraded("Circuit breaker is open"),
            CircuitBreakerState.HalfOpen => HealthCheckResult.Degraded("Circuit breaker is half-open"),
            _ => HealthCheckResult.Healthy("All resilience policies operational")
        });
    }
}