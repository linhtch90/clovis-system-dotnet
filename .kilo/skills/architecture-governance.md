# Skill: Clovis System — Architecture Governance

This skill equips an AI agent to understand, follow, and extend the Clovis System architecture governance rules enforced by NetArchTest.

## When to use

Use this skill whenever you need to:
- Add a new service or shared library
- Modify project references between services
- Add new public types to shared libraries
- Verify architecture compliance before committing

## Architecture Rules (src/Tests/Clovis.ArchitectureTests/ArchitectureRules.cs)

| Rule | Description |
|------|-------------|
| SharedLibraries_ShouldNotReferenceServices | Shared libs cannot depend on any service |
| Services_ShouldNotReferenceEachOtherDirectly | Services communicate via HTTP/MassTransit only |
| Domain_ShouldNotHaveExternalDependencies | Clovis.Common.Domain has zero infrastructure deps |
| Controllers_ShouldBeInControllersNamespace | Controllers in `*.Controllers`, end with `Controller` |
| Domain_ShouldOnlyContainRecordsAndEnums | Domain types: records, enums, interfaces, static classes |
| AllPublicTypes_ShouldHaveXmlDocumentation | All public types/members need `/// <summary>` |
| NoCircularDependencies_BetweenSharedLibraries | No circular refs among shared libs |
| Observability/Caching/Outbox_ShouldNotReferenceServices | Platform libs independent of services |

## Adding a New Service

1. Create `src/Services/Clovis.NewService/Clovis.NewService.csproj` inheriting `Directory.Build.props`
2. Add project references to `Clovis.Common.Domain`, `Clovis.Observability`, etc. as needed
3. Add to `ClovisSystem.sln`
4. Add to `Services` array in `ArchitectureRules.cs`
5. Add deployment manifests under `deploy/k8s/` and `deploy/docker/Dockerfile.dotnet10`
6. Update README services table and architecture diagram
7. Run `dotnet test src/Tests/Clovis.ArchitectureTests -c Release` to verify

## Adding a New Shared Library

1. Create `src/Shared/Clovis.NewLib/Clovis.NewLib.csproj` inheriting `Directory.Build.props`
2. Add to `ClovisSystem.sln`
3. Add to `SharedLibraries` array in `ArchitectureRules.cs`
4. Ensure zero references to any service project
5. Run architecture tests to verify no circular dependencies

## XML Documentation Requirements

- `GenerateDocumentationFile: true` in `Directory.Build.props`
- All public types must have `/// <summary>`
- All public members (methods, properties, fields, events, constructors) must have XML docs
- Missing documentation fails `AllPublicTypes_ShouldHaveXmlDocumentation` test

## Verification

```bash
dotnet test src/Tests/Clovis.ArchitectureTests --configuration Release
```
