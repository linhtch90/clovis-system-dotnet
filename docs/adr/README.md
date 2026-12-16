# Architecture Decision Records (ADRs)

ADRs capture the context, decision, and consequences of significant architectural choices in Clovis System. Each ADR is numbered sequentially and linked to the PR/commit that introduced it for reproducibility.

## ADR Index

| # | Title | Status | Date | Linked PR |
|---|-------|--------|------|-----------|
| 001 | [MassTransit / Hangfire Split](001-mass-transit-hangfire-split.md) | Accepted | 2026-01-15 | — |
| 002 | [EF Core 10 as Primary ORM](002-ef-core-orm.md) | Accepted | 2026-01-20 | — |
| 003 | [Classic Controllers over Minimal APIs](003-classic-controllers.md) | Accepted | 2026-01-22 | — |
| 004 | [Messaging & Scheduling](004-messaging-scheduling.md) | Accepted | 2026-02-01 | — |
| 005 | [Two-Tier Near-Cache](005-two-tier-cache.md) | Accepted | 2026-02-05 | — |

## Writing an ADR

Use the following template for new ADRs:

```markdown
# ADR NNN — Title

## Status
Accepted / Proposed / Deprecated / Superseded by ADR NNN

## Date
YYYY-MM-DD

## Context
Describe the problem, constraints, and forces at play. Include relevant metrics or benchmarks.

## Decision
State the decision clearly. Reference the linked PR/commit.

## Consequences
### Positive
- Benefit 1
- Benefit 2

### Negative
- Trade-off 1
- Trade-off 2

### Risks
- Risk 1 and mitigation

## Alternatives Considered
| Alternative | Pros | Cons | Rejected Because |
|-------------|------|------|------------------|
| Option A | ... | ... | ... |

## Related
- ADR NNN
- Blog post link
```

## Research Value

Each ADR documents not just *what* was decided, but *why* — including the research, trade-off analysis, and performance data that informed the decision. This makes the architecture auditable and teachable.
