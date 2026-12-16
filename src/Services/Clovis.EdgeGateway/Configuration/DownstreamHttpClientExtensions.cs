namespace Clovis.EdgeGateway.Configuration;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using Polly.Extensions.Http;
using Clovis.Observability.Middleware;

/// <summary>
/// Extension methods for configuring downstream HTTP clients with resilience.
/// </summary>
public static class DownstreamHttpClientExtensions
{
    public static IHttpClientBuilder AddDownstreamClient(
        this IServiceCollection services,
        string name,
        Action<HttpClient>? configureClient = null)
    {
        var builder = services.AddHttpClient(name, configureClient!)
            .AddHttpMessageHandler<CorrelationPropagationHandler>();

        builder.AddStandardResilienceHandler(options =>
        {
            var config = services.BuildServiceProvider()
                .GetRequiredService<IOptionsMonitor<DownstreamServicesOptions>>()
                .CurrentValue.Services[name];

            if (config.Resilience.CircuitBreakerEnabled)
            {
                options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(30);
                options.CircuitBreaker.FailureRatio = config.Resilience.FailureRatio;
                options.CircuitBreaker.MinimumThroughput = config.Resilience.MinimumThroughput;
                options.CircuitBreaker.BreakDuration = config.Resilience.BreakDuration;
            }

            if (config.Resilience.TimeoutEnabled)
            {
                options.TotalRequestTimeout.Timeout = config.Resilience.Timeout;
            }

            if (config.Resilience.RetryEnabled)
            {
                options.Retry.MaxRetryAttempts = config.Resilience.MaxRetries;
                options.Retry.Delay = TimeSpan.FromMilliseconds(100);
                options.Retry.BackoffType = DelayBackoffType.Exponential;
                options.Retry.UseJitter = true;
            }
        });

        return builder;
    }
}