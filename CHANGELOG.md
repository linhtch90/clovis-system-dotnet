# Changelog

All notable changes to Clovis System are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- `AGENTS.md` — AI/tooling agent guidelines for repository conventions
- `CODE_OF_CONDUCT.md` — Contributor Covenant v2.1 community standards
- `CODEOWNERS` — Team ownership by directory for PR review routing
- `.editorconfig` — C# and markdown code style conventions
- `.github/ISSUE_TEMPLATE/` — Bug report, feature request, and security vulnerability templates
- `PULL_REQUEST_TEMPLATE.md` — PR checklist with architecture compliance
- `.github/dependabot.yml` — Automated dependency updates (NuGet, GitHub Actions, Docker)
- `.github/workflows/codeql-analysis.yml` — CodeQL security scanning for C#
- `docs/README.md` — Documentation portal with research value framing
- `docs/adr/README.md` — Architecture Decision Record index and template
- `docs/diagrams/README.md` — Diagram index (C4 model, sequence, deployment)
- `CHANGELOG.md` — This file
- `RELEASE.md` — Release process and versioning policy

### Changed
- `global.json` — Pinned to stable .NET 10 SDK (`10.0.x`, `allowPrerelease: false`)
- `AllPublicTypes_ShouldHaveXmlDocumentation` architecture test — now actually enforces XML documentation on all public types and members (was a no-op)
- Fixed pre-existing compilation errors across `Clovis.Observability`, `Clovis.Caching`, `Clovis.Outbox`, `Clovis.EdgeGateway`, `Clovis.IngestionService`, `Clovis.RiskEngine`, `Clovis.BatchProcessor`, `Clovis.LedgerService`, `Clovis.QueryService`, `Clovis.StreamProcessor`
- Fixed `Clovis.ArchitectureTests` project references (wrong relative paths) and missing `System.Reflection` using

### Fixed
- `Clovis.Observability`: Polly 8.x `ResiliencePipelineProvider` → `ResiliencePipelineRegistry` namespace; removed unavailable `ConcurrencyLimiter`; fixed `CircuitBreakerState.GetState()` health check
- `Clovis.Observability`: Serilog `WithMachineName()`/`WithThreadId()` → `WithProperty("MachineName", ...)`/`WithProcessId()` removal; nullable fixes in `CorrelationMiddleware` and `GlobalProblemDetailsExceptionHandler`
- `Clovis.Caching`: Added `System.Collections.Concurrent` using; fixed `JsonSerializer.Deserialize` ambiguity; fixed obsolete `RedisChannel` implicit conversion → `RedisChannel.Literal()`
- `Clovis.Outbox`: Removed unavailable `UsePostgreSql()` on outbox configurator; added `Microsoft.Extensions.DependencyInjection` using for `CreateScope()`
- Multiple service `Program.cs` files: removed `namespace` declaration conflicting with top-level statements; added missing usings (`CorrelationPropagationHandler`, `ClovisObservability.Middleware`, `Microsoft.Extensions.Options`)
- `Clovis.BatchProcessor`: Added missing `BatchProcessorOptions` using; fixed `JsonSerializer` using; fixed `SagaDbContext` ambiguity; fixed `ExecuteAsync` → `Execute()` for Redis batch
- `Clovis.EdgeGateway`: Fixed XML comment `<0.5ms>` escaping; added missing `IOptions` and `CorrelationPropagationHandler` usings; fixed `DownstreamServicesOptions.Resilience` property access via `CurrentValue.Services[name]`
- `Clovis.QueryService` / `Clovis.StreamProcessor`: Added `Cassandra` using for `ConsistencyLevel`; added `Confluent.Kafka` using for `AutoOffsetReset`
- `Clovis.StreamProcessor`: Added `System.Threading.Channels` using for `Channel<T>`
- `Clovis.LedgerService`: Added `Clovis.Common.Domain` using for `LedgerEntryType`

### Removed
- None

## [1.0.0] — 2026-12-16

### Added
- Initial public release of Clovis System
- 7 microservices: EdgeGateway, IngestionService, RiskEngine, LedgerService, StreamProcessor, QueryService, BatchProcessor
- 4 shared libraries: Common.Domain, Observability, Caching, Outbox
- .NET 10, ASP.NET Core 10, EF Core 10, MassTransit 8, Hangfire
- 30-post blog series covering microservices, fintech architecture, .NET 10 deep dive, performance engineering, and production hardening
- NetArchTest architecture governance rules
- BenchmarkDotNet load and chaos tests
- Docker, Kubernetes, KEDA deployment manifests
- Complete README, CONTRIBUTING, SECURITY, LICENSE

---

## Versioning

This project follows [Semantic Versioning](https://semver.org/). Given the version MAJOR.MINOR.PATCH:

- **MAJOR** — Incompatible API changes
- **MINOR** — Backwards-compatible functionality additions
- **PATCH** — Backwards-compatible bug fixes

## Release Types

| Type | Example | Process |
|------|---------|---------|
| **Patch** | `1.0.0` → `1.0.1` | Bug fix, docs, CI — merge to main, tag |
| **Minor** | `1.0.0` → `1.1.0` | New feature — merge to main, tag |
| **Major** | `1.0.0` → `2.0.0` | Breaking change — release branch, changelog review, tag |

See [RELEASE.md](RELEASE.md) for the full release process.
