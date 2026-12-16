namespace Clovis.BatchProcessor.Sagas;

using Clovis.BatchProcessor.Jobs;
using Clovis.Common.Domain;
using MassTransit;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

/// <summary>
/// EOD Settlement Saga state.
/// </summary>
public sealed class EodSettlementState : SagaStateMachineInstance
{
    public Guid CorrelationId { get; set; }
    public string CurrentState { get; set; } = string.Empty;
    public string TenantId { get; set; } = string.Empty;
    public DateOnly SettlementDate { get; set; }
    public long TotalTransactions { get; set; }
    public decimal TotalVolume { get; set; }
    public decimal TotalFees { get; set; }
    public decimal NetSettlementAmount { get; set; }
    public decimal ExpectedVolume { get; set; }
    public decimal Discrepancy { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTimeOffset? ReconciledAt { get; set; }
    public string? ErrorMessage { get; set; }
    public int RetryCount { get; set; }
    public byte[]? Version { get; set; }
}

/// <summary>
/// Events for EOD Settlement Saga.
/// </summary>
public interface EodSettlementStarted
{
    string TenantId { get; }
    DateOnly SettlementDate { get; }
}

public interface EodSettlementCalculated
{
    long TotalTransactions { get; }
    decimal TotalVolume { get; }
    decimal TotalFees { get; }
    decimal NetSettlementAmount { get; }
    decimal ExpectedVolume { get; }
}

public interface EodSettlementReconciled
{
    decimal Discrepancy { get; }
    string Status { get; }
}

public interface EodSettlementFailed
{
    string ErrorMessage { get; }
}

/// <summary>
/// EOD Settlement Saga state machine.
/// Orchestrates the end-of-day reconciliation process with durable checkpointing.
/// </summary>
public sealed class EodSettlementSaga : MassTransitStateMachine<EodSettlementState>
{
    public State Pending { get; private set; } = null!;
    public State Calculating { get; private set; } = null!;
    public State Reconciling { get; private set; } = null!;
    public State Completed { get; private set; } = null!;
    public State Failed { get; private set; } = null!;

    public Event<EodSettlementStarted> Started { get; private set; } = null!;
    public Event<EodSettlementCalculated> Calculated { get; private set; } = null!;
    public Event<EodSettlementReconciled> Reconciled { get; private set; } = null!;
    public Event<EodSettlementFailed> FailedEvent { get; private set; } = null!;

    public EodSettlementSaga()
    {
        InstanceState(x => x.CurrentState);

        Event(() => Started, e => e.CorrelateBy((state, ctx) => state.TenantId == ctx.Message.TenantId && state.SettlementDate == ctx.Message.SettlementDate));
        Event(() => Calculated, e => e.CorrelateBy((state, ctx) => state.TenantId == ctx.Message.TenantId && state.SettlementDate == ctx.Message.SettlementDate));
        Event(() => Reconciled, e => e.CorrelateBy((state, ctx) => state.TenantId == ctx.Message.TenantId && state.SettlementDate == ctx.Message.SettlementDate));
        Event(() => FailedEvent, e => e.CorrelateBy((state, ctx) => state.TenantId == ctx.Message.TenantId && state.SettlementDate == ctx.Message.SettlementDate));

        Initially(
            When(Started)
                .Then(context =>
                {
                    context.Saga.TenantId = context.Message.TenantId;
                    context.Saga.SettlementDate = context.Message.SettlementDate;
                    context.Saga.Status = "PENDING";
                })
                .TransitionTo(Pending)
                .ThenAsync(async context => await PublishCalculateCommand(context)));

        During(Pending,
            When(Calculated)
                .Then(context =>
                {
                    context.Saga.TotalTransactions = context.Message.TotalTransactions;
                    context.Saga.TotalVolume = context.Message.TotalVolume;
                    context.Saga.TotalFees = context.Message.TotalFees;
                    context.Saga.NetSettlementAmount = context.Message.NetSettlementAmount;
                    context.Saga.ExpectedVolume = context.Message.ExpectedVolume;
                    context.Saga.Status = "CALCULATED";
                })
                .TransitionTo(Calculating)
                .ThenAsync(async context => await PublishReconcileCommand(context)));

        During(Calculating,
            When(Reconciled)
                .Then(context =>
                {
                    context.Saga.Discrepancy = context.Message.Discrepancy;
                    context.Saga.Status = context.Message.Status;
                    context.Saga.ReconciledAt = DateTimeOffset.UtcNow;
                })
                .TransitionTo(Reconciling)
                .ThenAsync(async context => await PublishCompleteCommand(context)));

        During(Reconciling,
            When(Reconciled)
                .Then(context =>
                {
                    context.Saga.Status = "RECONCILED";
                    context.Saga.ReconciledAt = DateTimeOffset.UtcNow;
                })
                .TransitionTo(Completed));

        DuringAny(
            When(FailedEvent)
                .Then(context =>
                {
                    context.Saga.ErrorMessage = context.Message.ErrorMessage;
                    context.Saga.Status = "FAILED";
                    context.Saga.RetryCount++;
                })
                .TransitionTo(Failed));

        SetCompletedWhenFinalized();
    }

    private Task PublishCalculateCommand(BehaviorContext<EodSettlementState> context)
    {
        // In a real implementation, this would send a command to calculate settlement
        return Task.CompletedTask;
    }

    private Task PublishReconcileCommand(BehaviorContext<EodSettlementState> context)
    {
        // In a real implementation, this would send a command to reconcile
        return Task.CompletedTask;
    }

    private Task PublishCompleteCommand(BehaviorContext<EodSettlementState> context)
    {
        // In a real implementation, this would send a command to complete
        return Task.CompletedTask;
    }
}

/// <summary>
/// Saga DbContext for persistence.
/// </summary>
public sealed class SagaDbContext : DbContext
{
    public DbSet<EodSettlementState> EodSettlementSagas => Set<EodSettlementState>();

    public SagaDbContext(DbContextOptions<SagaDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("public");

        modelBuilder.Entity<EodSettlementState>(entity =>
        {
            entity.HasKey(e => e.CorrelationId);
            entity.Property(e => e.CurrentState).HasMaxLength(64);
            entity.Property(e => e.TenantId).HasMaxLength(64);
            entity.Property(e => e.Status).HasMaxLength(32);
            entity.Property(e => e.TotalVolume).HasPrecision(19, 4);
            entity.Property(e => e.TotalFees).HasPrecision(19, 4);
            entity.Property(e => e.NetSettlementAmount).HasPrecision(19, 4);
            entity.Property(e => e.ExpectedVolume).HasPrecision(19, 4);
            entity.Property(e => e.Discrepancy).HasPrecision(19, 4);
            entity.HasIndex(e => new { e.TenantId, e.SettlementDate }).HasDatabaseName("ix_eod_sagas_tenant_date");
            entity.HasIndex(e => e.Status).HasDatabaseName("ix_eod_sagas_status");
        });
    }
}