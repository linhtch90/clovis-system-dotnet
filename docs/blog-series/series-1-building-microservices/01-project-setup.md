---
title: "Part 1: Project Setup — Monorepo, Directory.Build.props, Centralized Versioning"
series: "Series 1: Building .NET Microservices from Scratch"
tags: [.net10, microservices, monorepo, build, devops]
date: 2026-01-15
---

## TL;DR

Set up a production-ready .NET 10 monorepo with centralized versioning, SDK pinning, and consistent build configuration across 11 projects using `Directory.Build.props` and `global.json`.

## Why Monorepo?

For a financial platform with 7 services + 4 shared libraries, a monorepo provides:

- **Atomic commits** across service boundaries
- **Shared versioning** via `Directory.Build.props`
- **Single CI pipeline** with project filtering
- **Easy refactoring** across service boundaries
- **Unified tooling** (analyzers, formatters, tests)

## Repository Structure

```
clovis-system-dotnet/
├── ClovisSystem.sln                    # Solution file
├── Directory.Build.props               # Centralized build config
├── global.json                         # SDK pinning (10.0.100-preview.*)
├── docker-compose.yml                  # Full local stack
├── deploy/
│   ├── docker/Dockerfile.dotnet10      # Multi-stage R2R + PGO
│   ├── observability/                  # OTel, Loki, Prometheus, Grafana
│   └── k8s/                           # K8s manifests + KEDA
├── src/
│   ├── Shared/                         # 4 Platform Libraries
│   │   ├── Clovis.Common.Domain/
│   │   ├── Clovis.Observability/
│   │   ├── Clovis.Caching/
│   │   └── Clovis.Outbox/
│   ├── Services/                       # 7 Microservices
│   │   ├── Clovis.EdgeGateway/
│   │   ├── Clovis.IngestionService/
│   │   ├── Clovis.RiskEngine/
│   │   ├── Clovis.LedgerService/
│   │   ├── Clovis.StreamProcessor/
│   │   ├── Clovis.QueryService/
│   │   └── Clovis.BatchProcessor/
│   └── Tests/
│       ├── Clovis.LoadAndChaosTests/
│       └── Clovis.ArchitectureTests/
└── docs/                               # ADRs, Guides, Blog series
```

## Directory.Build.props — Single Source of Truth

```xml
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <WarningsNotAsErrors>CS1591;CS1573;NU1510;NU1603;NU1902;NU1903</WarningsNotAsErrors>
    <GenerateDocumentationFile>true</GenerateDocumentationFile>
    <NoWarn>$(NoWarn);1591</NoWarn>
    <EnablePreviewFeatures>true</EnablePreviewFeatures>
    <LangVersion>preview</LangVersion>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.SourceLink.GitHub" Version="8.0.0" PrivateAssets="All" />
  </ItemGroup>

  <PropertyGroup>
    <PublishRepositoryUrl>true</PublishRepositoryUrl>
    <EmbedUntrackedSources>true</EmbedUntrackedSources>
    <DebugType>embedded</DebugType>
    <ContinuousIntegrationBuild>true</ContinuousIntegrationBuild>
  </PropertyGroup>
</Project>
```

**Key settings:**
- `TreatWarningsAsErrors` — Zero warning policy
- `EnablePreviewFeatures` + `LangVersion:preview` — .NET 10 preview features
- `GenerateDocumentationFile` — XML docs for IntelliSense/OpenAPI
- `ContinuousIntegrationBuild` — Reproducible builds

## global.json — SDK Pinning

```json
{
  "sdk": {
    "version": "10.0.100-preview.1.25307.1",
    "rollForward": "latestFeature",
    "allowPrerelease": true
  }
}
```

Ensures every developer and CI agent uses the exact same SDK.

## Solution File — Project References

```bash
dotnet new sln -n ClovisSystem
dotnet sln add src/Shared/Clovis.Common.Domain/Clovis.Common.Domain.csproj
dotnet sln add src/Shared/Clovis.Observability/Clovis.Observability.csproj
# ... all 11 projects
```

## CI Pipeline — Project-Filtered Builds

```yaml
# .github/workflows/ci.yml
jobs:
  build:
    steps:
      - run: dotnet restore ClovisSystem.sln
      - run: dotnet build ClovisSystem.sln -c Release --no-restore
      - run: dotnet test ClovisSystem.sln -c Release --filter "FullyQualifiedName!~Benchmarks"
```

## What's Next

[Part 2: Domain-Driven Design — Records, Sealed Hierarchies, AsyncLocal Context](series-1-building-microservices/02-domain-driven-design.md) — Building the shared domain library with records, discriminated unions, and ambient context propagation.