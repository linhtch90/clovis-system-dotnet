namespace Clovis.QueryService;

using Clovis.QueryService.Adapters;
using Clovis.QueryService.Configuration;
using Clovis.Observability;
using Clovis.Caching;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Net.Http;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddEnvironmentVariables("CLovis_");

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApi();

builder.Services.Configure<QueryServiceOptions>(builder.Configuration.GetSection(QueryServiceOptions.SectionName));

// ClickHouse HTTP client
builder.Services.AddHttpClient<ClickHouseOlapQueryClient>(client =>
{
    var options = builder.Configuration.GetSection(QueryServiceOptions.SectionName).Get<QueryServiceOptions>();
    client.BaseAddress = new Uri(options?.ClickHouse.ConnectionString ?? "http://localhost:8123/");
    client.Timeout = TimeSpan.FromSeconds(options?.ClickHouse.QueryTimeoutSeconds ?? 30);
});

builder.Services.AddSingleton<ClickHouseOlapQueryClient>();

// ScyllaDB client
builder.Services.AddSingleton<ScyllaTelemetryQueryClient>();

// Two-tier near-caches for query results
builder.Services.AddSingleton(typeof(TwoTierNearCache<,>));

// Query service
builder.Services.AddSingleton<AnalyticsQueryService>();

builder.Services.AddClovisObservability(builder.Configuration, "clovis-query-service");
builder.Services.AddClovisCaching(builder.Configuration);

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseClovisObservability();
app.MapControllers();
app.MapHealthChecks("/health");

app.Run();