# Release Process

This document describes how Clovis System releases are cut, tagged, and published.

## Release Cadence

| Type | Frequency | Trigger |
|------|-----------|---------|
| **Patch** | As needed | Bug fixes, security patches, docs |
| **Minor** | Monthly | New features, non-breaking changes |
| **Major** | As needed | Breaking API changes |

## Pre-Release Checklist

Before cutting any release, the following must be complete:

1. **All CI checks pass** — build, unit tests, architecture tests, benchmarks
   ```bash
   dotnet build ClovisSystem.sln -c Release
   dotnet test ClovisSystem.sln -c Release --filter "FullyQualifiedName!~Benchmarks"
   dotnet test src/Tests/Clovis.ArchitectureTests -c Release
   ```

2. **Architecture governance passes** — NetArchTest rules (shared libs → services → domain)

3. **XML documentation enforced** — `AllPublicTypes_ShouldHaveXmlDocumentation` test passes

4. **CHANGELOG.md updated** — New entry under `[Unreleased]` with `Added` / `Changed` / `Fixed` / `Removed` sections

5. **Breaking changes documented** — If any public API changed, note it in CHANGELOG and update dependent docs

## Cutting a Release

### 1. Create a release branch

```bash
git checkout -b release/v1.1.0 main
```

### 2. Update version

Update `global.json` SDK pin if needed, and ensure `Directory.Build.props` conventions are unchanged.

### 3. Finalize CHANGELOG

Move `[Unreleased]` to a dated version entry:

```markdown
## [1.1.0] — 2026-01-15

### Added
- ...
```

Add a new `[Unreleased]` section at the top.

### 4. Commit and tag

```bash
git add CHANGELOG.md
git commit -m "chore(release): prepare v1.1.0"
git tag -a v1.1.0 -m "Release v1.1.0"
git push origin main --tags
```

### 5. GitHub Release

Create a GitHub Release from the tag with:
- Release notes copied from CHANGELOG entry
- Assets: Docker images, Helm charts, Kubernetes manifests

## Post-Release

1. Deploy to staging and run smoke tests
2. Announce in project channels
3. Create next `[Unreleased]` section in CHANGELOG
4. Close the release milestone and move open issues to the next milestone

## Version Pinning

The .NET SDK is pinned in `global.json`. Do not change the SDK version in a patch release unless it's a security patch. SDK version changes require a minor or major release.

## Dependabot

Dependabot creates PRs for dependency updates weekly. Review and merge these before cutting a release to ensure the dependency graph is current.
