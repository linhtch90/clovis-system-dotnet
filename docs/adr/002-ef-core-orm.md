# ADR 002: EF Core 10 as Primary ORM with Compiled Models

**Status**: Accepted
**Date**: 2026-12-16

## Context
Need a robust ORM for PostgreSQL with migrations, LINQ, and performance optimization.

## Decision
Use EF Core 10 with:
- **Compiled Models** for AOT-ready startup and performance
- **Code-first migrations** (`dotnet ef migrations add`)
- **ExecuteUpdateAsync/ExecuteDeleteAsync** for hot paths (bypass change tracker)
- **Dapper** only for raw SQL in outbox relay worker

## Consequences
- ✅ Full LINQ support, change tracking, migrations
- ✅ Compiled models = faster startup, smaller memory
- ⚠️ Hot paths need explicit optimization

## References
- [EF Core Performance](https://learn.microsoft.com/ef/core/performance/)
- [Compiled Models](https://learn.microsoft.com/ef/core/performance/advanced#compiled-models)