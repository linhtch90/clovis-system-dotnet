# Contributing to Clovis System

Thank you for your interest in contributing! This document outlines the process and standards for contributions.

## Getting Started

### Prerequisites
- .NET 10 SDK (preview)
- Docker & Docker Compose
- Git

### Local Setup
```bash
git clone https://github.com/linhtch90/clovis-system-dotnet.git
cd clovis-system-dotnet
dotnet restore
dotnet build -c Release
```

## Development Workflow

### 1. Create a Feature Branch
```bash
git checkout -b feature/your-feature-name
```

### 2. Make Changes
- Follow the coding standards below
- Add/update tests for new functionality
- Update documentation as needed

### 3. Run Verification
```bash
# Build and test
dotnet build -c Release
dotnet test -c Release --filter "FullyQualifiedName!~Benchmarks"
dotnet test src/Tests/Clovis.ArchitectureTests -c Release

# If adding benchmarks
dotnet run --project src/Tests/Clovis.LoadAndChaosTests -c Release -- --job ThroughputBenchmark
```

### 4. Submit PR
- Push your branch
- Open a Pull Request against `main`
- Ensure CI passes

## Coding Standards

### C# Style
- **Target Framework**: .NET 10 (`net10.0`)
- **Nullable**: Enabled (`<Nullable>enable</Nullable>`)
- **Warnings as Errors**: Enabled (`<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`)
- **Documentation**: Generate XML docs (`<GenerateDocumentationFile>true</GenerateDocumentationFile>`)
- **Language Version**: Preview (`<LangVersion>preview</LangVersion>`)

### Patterns
- **Records** for immutable DTOs
- **Sealed hierarchies** for discriminated unions (`RiskDecision`)
- **AsyncLocal<T>** for ambient context propagation
- **Channel<T>** for producer/consumer with backpressure
- **StructuredTaskScope** for deadline-bounded parallel execution
- **Classic Controllers** with `[ApiController]`, `[Route]`, `IActionResult`
- **EF Core 10** with compiled models for hot paths
- **MassTransit** for messaging/sagas, **Hangfire** for scheduling

### Architecture Rules (Enforced by NetArchTest)
1. Shared libraries (`Clovis.Common.Domain`, `Clovis.Observability`, `Clovis.Caching`, `Clovis.Outbox`) must NOT reference services
2. Services must NOT reference each other directly (communicate via HTTP/MassTransit)
3. Domain library must have zero infrastructure dependencies
4. Controllers must reside in `*.Controllers` namespace and end with `Controller`
5. Domain types must be records, enums, interfaces, or static classes

## Testing Requirements

### Test Pyramid (5 Layers)
| Layer | Tool | When |
|-------|------|------|
| Unit | xUnit | Every PR |
| Integration | xUnit + Testcontainers | Every PR |
| Contract | OpenAPI/Pact | Nightly |
| Load/Benchmark | BenchmarkDotNet | Main branch |
| Chaos | Polly.Contrib.Simmy | Main branch |

### Benchmark Targets
| Benchmark | Target |
|-----------|--------|
| Throughput | 21,186 – 23,500+ req/sec |
| P50 Latency | ~0.6ms |
| P95 Latency | ~7.8ms |
| P99 Latency | ~13.6ms |
| Batch Throughput | 22,311 records/sec |
| EOD Reconciliation | 139ms |

## Commit Convention

Use conventional commits:
```
feat: add new risk check for velocity
fix: resolve idempotency race condition
docs: update onboarding guide
refactor: extract partitioner interface
test: add chaos test for Redis blackout
```

## Pull Request Checklist

- [ ] Builds successfully (`dotnet build -c Release`)
- [ ] All tests pass (`dotnet test -c Release`)
- [ ] Architecture tests pass (`dotnet test src/Tests/Clovis.ArchitectureTests -c Release`)
- [ ] Documentation updated
- [ ] No new warnings
- [ ] Benchmarks meet targets (if applicable)

## Code Review

Reviewers will check:
1. Correctness and edge cases
2. Performance implications
3. Architectural compliance
4. Test coverage
5. Documentation clarity

## Reporting Issues

- **Bugs**: Use GitHub Issues with reproduction steps
- **Security**: See [SECURITY.md](SECURITY.md)
- **Features**: Discuss in GitHub Discussions first

## License

By contributing, you agree that your contributions will be licensed under the MIT License.