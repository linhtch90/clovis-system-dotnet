using Clovis.RiskEngine.Configuration;
using Clovis.RiskEngine.Service;
using Clovis.Observability;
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

builder.Services.Configure<RiskEngineOptions>(builder.Configuration.GetSection(RiskEngineOptions.SectionName));

builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
{
    var options = sp.GetRequiredService<IOptions<RiskEngineOptions>>().Value;
    var config = ConfigurationOptions.Parse(options.VelocityCheck.RedisConnectionString);
    config.DefaultDatabase = options.VelocityCheck.Database;
    config.AbortOnConnectFail = false;
    return ConnectionMultiplexer.Connect(config);
});

builder.Services.AddMemoryCache(options =>
{
    var riskOptions = builder.Configuration.GetSection(RiskEngineOptions.SectionName).Get<RiskEngineOptions>();
    options.SizeLimit = riskOptions?.RuleEngine.CacheSizeLimit ?? 10000;
});

builder.Services.AddSingleton<ParallelRiskEvaluationService>();

builder.Services.AddClovisObservability(builder.Configuration, "clovis-risk-engine");

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseClovisObservability();
app.MapControllers();
app.MapHealthChecks("/health");

app.Run();