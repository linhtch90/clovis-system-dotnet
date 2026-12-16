using Clovis.Caching;
using Clovis.LedgerService.Configuration;
using Clovis.LedgerService.Domain;
using Clovis.LedgerService.Persistence;
using Clovis.Observability;
using Clovis.Outbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddEnvironmentVariables("CLovis_");

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApi();

builder.Services.Configure<LedgerOptions>(builder.Configuration.GetSection(LedgerOptions.SectionName));

builder.Services.AddDbContext<LedgerDbContext>((sp, options) =>
{
    var config = sp.GetRequiredService<IOptions<LedgerOptions>>().Value;
    options.UseNpgsql(config.ConnectionString, npgsql =>
    {
        npgsql.MigrationsHistoryTable("__ef_migrations_history", "public");
        npgsql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(5), null);
        npgsql.CommandTimeout(config.CommandTimeout);
    });
});

builder.Services.AddClovisObservability(builder.Configuration, "clovis-ledger-service");
builder.Services.AddClovisCaching(builder.Configuration);
builder.Services.AddClovisOutbox(builder.Configuration, x =>
{
    x.UsingInMemory((ctx, cfg) => cfg.ConfigureEndpoints(ctx));
});

builder.Services.AddScoped<LedgerCommandService>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseClovisObservability();
app.MapControllers();
app.MapHealthChecks("/health");

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<LedgerDbContext>();
    await db.Database.MigrateAsync();
}

app.Run();