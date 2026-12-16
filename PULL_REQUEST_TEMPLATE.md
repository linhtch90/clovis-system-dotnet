# Pull Request Template

Thank you for contributing to Clovis System! Please complete the following checklist.

## Description

Briefly describe what this PR changes and why.

## Related issue(s)

- Fixes # (issue number)
- Related to # (issue number)

## Type of change

- [ ] Bug fix (non-breaking change which fixes an issue)
- [ ] New feature (non-breaking change which adds functionality)
- [ ] Breaking change (fix or feature that would cause existing functionality to change)
- [ ] Documentation only
- [ ] Refactoring (no functional change)
- [ ] Performance / benchmark
- [ ] Security
- [ ] Build / CI / infrastructure

## Checklist

- [ ] I have read CONTRIBUTING.md
- [ ] Build succeeds (`dotnet build ClovisSystem.sln -c Release`)
- [ ] All tests pass (`dotnet test -c Release --filter "FullyQualifiedName!~Benchmarks"`)
- [ ] Architecture tests pass (`dotnet test src/Tests/Clovis.ArchitectureTests -c Release`)
- [ ] I have added/updated tests for new functionality
- [ ] I have updated documentation as needed (README, docs, ADRs, blog posts)
- [ ] My commit messages follow conventional commits (`feat:`, `fix:`, `docs:`, ...)
- [ ] No new compiler warnings
- [ ] XML documentation added for all new public types

## Architecture compliance

- [ ] Shared libraries do NOT reference services
- [ ] Services do NOT reference each other directly (HTTP/MassTransit only)
- [ ] Domain library (`Clovis.Common.Domain`) has zero infrastructure dependencies
- [ ] No circular dependencies between shared libraries

## Research / documentation impact

Does this change affect any documented research topic (Little's Law, USL, structured concurrency, idempotency, outbox, etc.)? If yes, which blog post or ADR should be updated?

## Screenshots / benchmarks

If applicable, add benchmark results, flamegraphs, or screenshots.
