# Clovis System — Agent Guidelines

This document describes conventions for AI agents and tooling working on the Clovis System repository.

## Project Overview

Clovis System is a production-grade, cloud-native financial transaction processing platform built on **.NET 10**, **ASP.NET Core 10**, **EF Core 10**, **MassTransit 8**, and **Hangfire**. It models the core payment & risk backbone of fintech platforms, handling synchronous checkout, real-time event streaming, and high-throughput batch workloads.

## Repository Layout

```
.
├── src/
│   ├── Shared/                 # Platform libraries (no service references)
│   │   ├── Clovis.Common.Domain/      # Records, sealed hierarchies, AsyncLocal context
│   │   ├── Clovis.Observability/      # Correlation middleware, RFC 9457, OTel/Serilog
│   │   ├── Clovis.Caching/            # Two-tier near cache, Lua idempotency
│   │   └── Clovis.Outbox/             # Transactional outbox (EF Core + MassTransit)
│   ├── Services/               # 7 independently deployable microservices
│   │   ├── Clovis.EdgeGateway/        # API gateway, YARP, Lua rate limiting
│   │   ├── Clovis.IngestionService/   # Fast-path orchestration, idempotency
│   │   ├── Clovis.RiskEngine/         # Parallel risk evaluation, structured concurrency
│   │   ├── Clovis.LedgerService/      # ACID ledger, optimistic locking, outbox
│   │   ├── Clovis.StreamProcessor/    # Kafka consumer, polyglot sinks
│   │   ├── Clovis.QueryService/       # CQRS read API, OLAP + telemetry
│   │   └── Clovis.BatchProcessor/     # Partitioned batch, EOD settlement, Hangfire
│   └── Tests/
│       ├── Clovis.ArchitectureTests/  # NetArchTest governance rules
│       └── Clovis.LoadAndChaosTests/  # BenchmarkDotNet + chaos tests
├── docs/                       # Developer guides, ADRs, blog series
├── deploy/                     # Docker, Kubernetes, observability configs
├── .github/                    # CI/CD, issue/PR templates
├── ClovisSystem.sln
├── Directory.Build.props       # Shared build conventions (net10.0, nullable, warnings-as-errors)
├── global.json                 # .NET SDK pinning
└── README.md
```

## Build Conventions (Directory.Build.props)

All projects inherit these settings. Do not override unless justified in a PR.

- `TargetFramework`: `net10.0`
- `ImplicitUsings`: `enable`
- `Nullable`: `enable`
- `TreatWarningsAsErrors`: `true`
- `GenerateDocumentationFile`: `true` (XML docs required on public types)
- `LangVersion`: `preview`
- `EnablePreviewFeatures`: `true`

## Coding Standards

- Use **records** for immutable DTOs and value types.
- Use **sealed record hierarchies** for discriminated unions (e.g. `RiskDecision`).
- Use **`AsyncLocal<T>`** for ambient request context propagation (not `HttpContext`).
- Use **`Channel<T>`** for producer/consumer with backpressure.
- Use **`StructuredTaskScope`** for deadline-bounded parallel execution.
- Use **classic controllers** (`[ApiController]`, `[Route]`, `IActionResult`), not Minimal APIs.
- Use **EF Core 10** with compiled models on hot paths.
- All public types must have XML documentation (`/// <summary>`).
- Follow conventional commits (`feat:`, `fix:`, `docs:`, `refactor:`, `test:`, `chore:`).

## Architecture Rules (Enforced by NetArchTest)

1. Shared libraries must NOT reference services.
2. Services must NOT reference each other directly (HTTP/MassTransit only).
3. Domain library (`Clovis.Common.Domain`) must have zero infrastructure dependencies.
4. Controllers must reside in `*.Controllers` namespace and end with `Controller`.
5. Domain types must be records, enums, interfaces, or static classes.
6. No circular dependencies between shared libraries.

## Verification Commands

```bash
# Restore & build
dotnet restore ClovisSystem.sln
dotnet build ClovisSystem.sln --configuration Release

# Unit tests (exclude benchmarks)
dotnet test ClovisSystem.sln --configuration Release --filter "FullyQualifiedName!~Benchmarks"

# Architecture governance tests
dotnet test src/Tests/Clovis.ArchitectureTests --configuration Release

# Benchmarks (main branch only)
dotnet run --project src/Tests/Clovis.LoadAndChaosTests --configuration Release -- --job ThroughputBenchmark

# Full verification
dotnet build -c Release && dotnet test -c Release --filter "FullyQualifiedName!~Benchmarks" && dotnet test src/Tests/Clovis.ArchitectureTests -c Release
```

## Documentation Conventions

- Blog posts live under `docs/blog-series/series-*/` with YAML frontmatter (`title`, `series`, `tags`, `date`).
- ADRs live under `docs/adr/NNNN-title.md`.
- Developer guides live under `docs/developer-guide/`.
- Each blog post should link to a tagged commit for reproducibility.
- Include TL;DR, Context, Implementation, Benchmarks/Proof, Trade-offs, Next Steps in each post.

## Adding a New Service

1. Create `src/Services/Clovis.NewService/Clovis.NewService.csproj` inheriting `Directory.Build.props`.
2. Add project reference to `Clovis.Common.Domain`, `Clovis.Observability`, etc. as needed.
3. Add to `ClovisSystem.sln`.
4. Add to `Services` array in `ArchitectureRules.cs`.
5. Add deployment manifests under `deploy/k8s/` and `deploy/docker/Dockerfile.dotnet10` build args.
6. Update README services table and architecture diagram.

## Communication

- Do not commit unless explicitly asked by the user.
- Run build + tests + architecture tests before reporting completion.
- Update documentation (README, docs, blog) when changing public APIs or architecture.

## AI Agent Skills

The following skills are available in `.kilo/skills/` to help agents work effectively with this repository:

| Skill | File | Purpose |
|-------|------|---------|
| Build, Test, Verify | `.kilo/skills/dotnet-build-test.md` | Build solution, run tests, run architecture governance |
| Diagram Generation | `.kilo/skills/diagram-generation.md` | Create/edit PlantUML diagrams, generate SVGs |
| Blog Writing | `.kilo/skills/blog-writing.md` | Write research-quality blog posts with diagrams |
| Architecture Governance | `.kilo/skills/architecture-governance.md` | Understand and follow NetArchTest rules |

When working on this repository, load the relevant skill before starting a task:
- Build/test work → load `dotnet-build-test`
- Diagram work → load `diagram-generation`
- Blog/documentation → load `blog-writing`
- New service/library → load `architecture-governance`
