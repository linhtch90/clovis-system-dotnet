namespace Clovis.Outbox;

using Clovis.Outbox.Entities;
using Clovis.Outbox.Relay;
using MassTransit;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Extension methods for registering Clovis outbox with MassTransit.
/// </summary>
public static class ClovisOutboxExtensions
{
    public static IServiceCollection AddClovisOutbox(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<IBusRegistrationConfigurator>? configureMassTransit = null)
    {
        services.Configure<OutboxRelayOptions>(configuration.GetSection(OutboxRelayOptions.SectionName));

        services.AddDbContext<OutboxDbContext>((sp, options) =>
        {
            var connectionString = configuration.GetConnectionString("PostgreSQL")
                ?? configuration["ConnectionStrings:PostgreSQL"]
                ?? "Host=localhost;Database=clovis;Username=postgres;Password=postgres";

            options.UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsHistoryTable("__ef_migrations_history", "public");
                npgsql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(5), null);
            });
        });

        services.AddMassTransit(x =>
        {
            x.AddEntityFrameworkOutbox<OutboxDbContext>(o =>
            {
                o.QueryDelay = TimeSpan.FromSeconds(1);
                o.UsePostgreSql();
                o.DuplicateDetectionWindow = TimeSpan.FromHours(24);
            });

            x.UsingInMemory((context, cfg) =>
            {
                cfg.ConfigureEndpoints(context);
            });

            configureMassTransit?.Invoke(x);
        });

        services.AddHostedService<OutboxRelayWorker>();
        services.AddScoped<ITransactionalOutboxPublisher, TransactionalOutboxPublisher>();

        return services;
    }
}