using Clovis.EdgeGateway.Configuration;
using Clovis.EdgeGateway.RateLimit;
using Clovis.Observability;
using Clovis.Observability.Middleware;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddEnvironmentVariables("CLovis_");

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApi();

builder.Services.Configure<RateLimitOptions>(builder.Configuration.GetSection(RateLimitOptions.SectionName));
builder.Services.Configure<DownstreamServicesOptions>(builder.Configuration.GetSection(DownstreamServicesOptions.SectionName));

builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
{
    var options = sp.GetRequiredService<IOptions<RateLimitOptions>>().Value;
    var config = ConfigurationOptions.Parse(options.RedisConnectionString);
    config.DefaultDatabase = options.Database;
    config.AbortOnConnectFail = false;
    return ConnectionMultiplexer.Connect(config);
});

builder.Services.AddSingleton<RedisTokenBucketRateLimiter>();

builder.Services.AddHttpClient("ingestion-service", client =>
{
    var downstream = builder.Configuration.GetSection(DownstreamServicesOptions.SectionName).Get<DownstreamServicesOptions>();
    var svc = downstream?.Services?.GetValueOrDefault("ingestion-service");
    client.BaseAddress = new Uri(svc?.BaseUrl ?? "http://localhost:8081/");
    client.Timeout = TimeSpan.FromSeconds(svc?.TimeoutSeconds ?? 30);
})
.AddHttpMessageHandler<CorrelationPropagationHandler>();

builder.Services.AddClovisObservability(builder.Configuration, "clovis-edge-gateway");

builder.Services.AddTransient<RateLimitMiddleware>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseClovisObservability();
app.UseMiddleware<RateLimitMiddleware>();
app.MapControllers();
app.MapHealthChecks("/health");

app.Run();