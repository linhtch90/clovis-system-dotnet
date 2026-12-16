---
title: "Part 1: Schema Evolution — EF Core Migrations, ClickHouse ALTER, ScyllaDB TWCS"
series: "Series 5: Advanced Topics & Production Hardening"
tags: [.net10, schema-evolution, migrations, clickhouse, scylladb, zero-downtime]
date: 2026-05-28
---

## TL;DR

Zero-downtime schema evolution across PostgreSQL (EF Core), ClickHouse (ALTER), and ScyllaDB (TWCS) with backward-compatible deployments.

## PostgreSQL — EF Core Migrations

```bash
# Create migration
dotnet ef migrations add AddRiskScoreIndex --project src/Services/Clovis.LedgerService

# Apply (CI/CD)
dotnet ef database update --project src/Services/Clovis.LedgerService
```

**Zero-Downtime Rules:**
1. **Add columns** as nullable, backfill, then make required
2. **Never drop columns** in use — mark deprecated, remove next version
3. **Indexes** — `CREATE INDEX CONCURRENTLY` (PostgreSQL 12+)
4. **Hot paths** — Use `ExecuteUpdateAsync` for DDL-like updates

```csharp
// EF Core 8+ ExecuteUpdateAsync (bypasses change tracker)
await db.Database.ExecuteSqlRawAsync(@"
    CREATE INDEX CONCURRENTLY ix_ledger_entries_account_created 
    ON ledger_entries (account_id, created_at DESC)");
```

## ClickHouse — ALTER TABLE

```sql
-- Add column (instant, metadata-only)
ALTER TABLE clovis.validated_transactions 
ADD COLUMN new_field String DEFAULT '';

-- Modify column (creates new version, async)
ALTER TABLE clovis.validated_transactions 
MODIFY COLUMN amount Decimal64(4);

-- Add index (async)
ALTER TABLE clovis.validated_transactions 
ADD INDEX idx_tenant_region (tenant_id, region) TYPE minmax GRANULARITY 4;
```

**Best Practices:**
- Use `DEFAULT` for new columns (instant)
- `MODIFY COLUMN` is async — monitor `system.mutations`
- Partition by time for easy TTL cleanup

## ScyllaDB — TimeWindowCompactionStrategy (TWCS)

```sql
-- TWCS for time-series (auto-expires old data)
CREATE TABLE clovis.telemetry_by_tenant_day (
    tenant_id text,
    bucket_day date,
    occurred_at timestamp,
    -- ...
    PRIMARY KEY ((tenant_id, bucket_day), occurred_at)
) WITH CLUSTERING ORDER BY (occurred_at DESC)
  AND compaction = {'class': 'TimeWindowCompactionStrategy'}
  AND default_time_to_live = 2592000; -- 30 days
```

**Schema Changes:**
```sql
-- Add column (instant)
ALTER TABLE clovis.telemetry_by_tenant_day ADD new_field text;

-- Cannot modify clustering key — create new table + dual-write + backfill
```

## Zero-Downtime Deployment Pattern

```mermaid
graph LR
    A[Deploy v1] --> B[Dual-write v1+v2]
    B --> C[Backfill]
    C --> D[Switch reads to v2]
    D --> E[Remove v1]
```

**EF Core Migration Strategy:**
```csharp
// Migration 1: Add nullable column
public partial class AddNewField : Migration
{
    protected override void Up(MigrationBuilder mb)
    {
        mb.AddColumn<string>("new_field", "ledger_entries", nullable: true);
    }
}

// Migration 2: Backfill (separate deployment)
public partial class BackfillNewField : Migration
{
    protected override void Up(MigrationBuilder mb)
    {
        mb.Sql("UPDATE ledger_entries SET new_field = 'default' WHERE new_field IS NULL");
    }
}

// Migration 3: Make required (after backfill verified)
public partial class MakeNewFieldRequired : Migration
{
    protected override void Up(MigrationBuilder mb)
    {
        mb.AlterColumn<string>("new_field", "ledger_entries", nullable: false);
    }
}
```

## What's Next

[Part 2: Multi-Tenant Isolation — Rate Limits, Resource Quotas, Noisy Neighbor](series-5-production-hardening/02-multi-tenant-isolation.md) — Per-tenant config, KEDA scaling, and noisy neighbor protection.