# Skill: Clovis System — Build, Test, and Verify

This skill equips an AI agent to build, test, and verify the Clovis System .NET 10 solution.

## When to use

Use this skill whenever you need to:
- Build the ClovisSystem.sln solution
- Run unit tests (excluding benchmarks)
- Run architecture governance tests (NetArchTest)
- Verify the full solution compiles with zero warnings

## Prerequisites

- .NET 10 SDK installed (`dotnet --version` → 10.0.x)
- Working directory is the repository root (`/home/boris/devspace/clovis-system-dotnet`)

## Commands

### Restore & Build

```bash
dotnet restore ClovisSystem.sln
dotnet build ClovisSystem.sln --configuration Release
```

Expected outcome: `Build succeeded. 0 Error(s) 0 Warning(s)`

### Unit Tests (exclude benchmarks)

```bash
dotnet test ClovisSystem.sln --configuration Release --filter "FullyQualifiedName!~Benchmarks"
```

Expected outcome: All tests pass, 0 failed.

### Architecture Governance Tests

```bash
dotnet test src/Tests/Clovis.ArchitectureTests --configuration Release
```

Expected outcome: All architecture rules pass (shared libs → services → domain boundaries, XML documentation, etc.)

### Full Verification (CI-equivalent)

```bash
dotnet build -c Release && dotnet test -c Release --filter "FullyQualifiedName!~Benchmarks" && dotnet test src/Tests/Clovis.ArchitectureTests -c Release
```

## Key Conventions

- TargetFramework: `net10.0`
- Nullable: `enable`
- TreatWarningsAsErrors: `true`
- GenerateDocumentationFile: `true` (XML docs required on all public types)
- LangVersion: `preview`
- All public types must have XML documentation (`/// <summary>`)
- Follow conventional commits (`feat:`, `fix:`, `docs:`, `refactor:`, `test:`, `chore:`)

## Architecture Rules (Enforced by NetArchTest)

1. Shared libraries must NOT reference services.
2. Services must NOT reference each other directly (HTTP/MassTransit only).
3. Domain library (`Clovis.Common.Domain`) must have zero infrastructure dependencies.
4. Controllers must reside in `*.Controllers` namespace and end with `Controller`.
5. Domain types must be records, enums, interfaces, or static classes.
6. No circular dependencies between shared libraries.

## Common Pitfalls

- Do NOT add `namespace` declarations to `Program.cs` files that use top-level statements.
- Do NOT reference `Polly.ResiliencePipelineProvider` — use `Polly.Registry.ResiliencePipelineRegistry` (Polly 8.x).
- Do NOT use `Serilog` extensions like `WithMachineName()` / `WithThreadId()` — use `WithProperty()` / `WithProcessId()`.
- Do NOT use `Confluent.Kafka.ConsumerConfig.MaxPollRecords` — not available in this version.
- Do NOT use `MassTransit.EntityFrameworkCoreIntegration.SagaDbContext` without disambiguating from local `SagaDbContext`.
