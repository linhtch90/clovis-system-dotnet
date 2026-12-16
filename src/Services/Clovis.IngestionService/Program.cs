using Clovis.Caching;
using Clovis.IngestionService.Configuration;
using Clovis.IngestionService.Orchestration;
using Clovis.Observability;
using Clovis.Observability.Middleware;
using Clovis.Outbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddEnvironmentVariables("CLovis_");

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApi();

builder.Services.Configure<IngestionOptions>(builder.Configuration.GetSection(IngestionOptions.SectionName));

builder.Services.AddHttpClient("risk-engine", client =>
{
    var options = builder.Configuration.GetSection(IngestionOptions.SectionName).Get<IngestionOptions>();
    var svc = options?.RiskEngine;
    client.BaseAddress = new Uri(svc?.BaseUrl ?? "http://localhost:8082/");
    client.Timeout = TimeSpan.FromSeconds(svc?.TimeoutSeconds ?? 10);
})
.AddHttpMessageHandler<CorrelationPropagationHandler>()
.AddStandardResilienceHandler(o =>
{
    var options = builder.Configuration.GetSection(IngestionOptions.SectionName).Get<IngestionOptions>();
    var resilience = options?.RiskEngine.Resilience;
    if (resilience?.CircuitBreakerEnabled == true)
    {
        o.CircuitBreaker.FailureRatio = 0.5;
        o.CircuitBreaker.MinimumThroughput = 10;
        o.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(30);
    }
    if (resilience?.TimeoutEnabled == true)
    {
        o.TotalRequestTimeout.Timeout = resilience.Timeout;
    }
});

builder.Services.AddHttpClient("ledger-service", client =>
{
    var options = builder.Configuration.GetSection(IngestionOptions.SectionName).Get<IngestionOptions>();
    var svc = options?.LedgerService;
    client.BaseAddress = new Uri(svc?.BaseUrl ?? "http://localhost:8083/");
    client.Timeout = TimeSpan.FromSeconds(svc?.TimeoutSeconds ?? 10);
})
.AddHttpMessageHandler<CorrelationPropagationHandler>()
.AddStandardResilienceHandler(o =>
{
    var options = builder.Configuration.GetSection(IngestionOptions.SectionName).Get<IngestionOptions>();
    var resilience = options?.LedgerService.Resilience;
    if (resilience?.CircuitBreakerEnabled == true)
    {
        o.CircuitBreaker.FailureRatio = 0.5;
        o.CircuitBreaker.MinimumThroughput = 10;
        o.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(30);
    }
    if (resilience?.TimeoutEnabled == true)
    {
        o.TotalRequestTimeout.Timeout = resilience.Timeout;
    }
});

builder.Services.AddClovisObservability(builder.Configuration, "clovis-ingestion-service");
builder.Services.AddClovisCaching(builder.Configuration);
builder.Services.AddClovisOutbox(builder.Configuration);

builder.Services.AddScoped<IngestionOrchestrationUseCase>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseClovisObservability();
app.MapControllers();
app.MapHealthChecks("/health");

app.Run();