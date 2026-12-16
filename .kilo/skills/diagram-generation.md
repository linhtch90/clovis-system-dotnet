# Skill: Clovis System — Diagram Generation (PlantUML)

This skill equips an AI agent to create, edit, and regenerate architecture diagrams for the Clovis System using PlantUML.

## When to use

Use this skill whenever you need to:
- Create a new architecture diagram
- Edit an existing `.puml` diagram source file
- Regenerate SVG output from PlantUML source
- Add diagrams to blog posts or documentation

## Prerequisites

- PlantUML installed (`plantuml -version` → 1.2020.02+)
- Java Runtime installed
- Graphviz `dot` available (`/usr/bin/dot`)

## Directory Structure

```
docs/diagrams/
├── *.puml          # PlantUML source files (version controlled)
├── *.svg           # Rendered SVG output (generated from .puml)
├── *.mmd           # Mermaid source files
├── README.md       # Diagram catalog and rendering instructions
```

## Commands

### Generate SVG from PlantUML

```bash
# Single diagram
plantuml -tsvg docs/diagrams/<diagram-name>.puml

# All diagrams
plantuml -tsvg docs/diagrams/*.puml
```

### Generate SVG from Mermaid

```bash
mmdc -i docs/diagrams/<diagram-name>.mmd -o docs/diagrams/<diagram-name>.svg
```

### Validate PlantUML Syntax

```bash
docker run --rm -v $(pwd):/data plantuml/plantuml -checkonly /data/docs/diagrams/*.puml
```

## Diagram Conventions

- All diagrams stored as `.puml` source (authoritative) + `.svg` output (rendered)
- SVGs committed to repository for immediate viewing in GitHub
- Use `skinparam` for consistent styling (colors, fonts, borders)
- C4 model conventions: System Context (L1), Container (L2), Component (L3)
- Sequence diagrams for interaction flows
- State diagrams for state machines (circuit breaker, idempotency)
- Component diagrams for internal service structure

## Existing Diagrams

| File | Type | Description |
|------|------|-------------|
| `system-context.puml` | C4 L1 | External actors and system boundary |
| `container-diagram.puml` | C4 L2 | Services, data stores, infrastructure |
| `component-diagram.puml` | C4 L3 | Internal components per service |
| `deployment.puml` | Deployment | K8s cluster, namespaces, autoscaling |
| `sequence-checkout.puml` | Sequence | Synchronous checkout flow |
| `sequence-settlement.puml` | Sequence | EOD settlement reconciliation |
| `circuit-breaker.puml` | State | Circuit breaker state transitions |
| `idempotency-state-machine.puml` | State | Idempotency key states |
| `two-tier-cache.puml` | Component | L1/L2 cache + Pub/Sub invalidation |
| `structured-concurrency.puml` | Activity | Deadline-bounded parallel execution |
| `channel-backpressure.puml` | Activity | Channel<T> backpressure and micro-batching |
| `latency-budget.puml` | Component | 15ms P99 pipeline decomposition |
| `littles-law.puml` | Conceptual | L = λ × W queueing theory |
| `usl-curve.puml` | Conceptual | Universal Scalability Law |
| `transactional-outbox.puml` | Component | Zero dual-write outbox flow |

## Adding a New Diagram

1. Create `<name>.puml` in `docs/diagrams/`
2. Add `@startuml` / `@enduml` with `title`
3. Use `skinparam` for styling consistency
4. Run `plantuml -tsvg <name>.puml` to generate SVG
5. Commit both `.puml` and `.svg`
6. Add entry to `docs/diagrams/README.md` catalog
7. Embed SVG in relevant blog post or documentation page

## Common Pitfalls (PlantUML v1.2020.02)

- Avoid `state "name" as alias <<stereotype>> { ... }` nested state content — may not render
- `container_db` may not be supported — use `database` or `rectangle` instead
- `node`/`namespace` nesting in deployment diagrams may cause errors — flatten structure
- `par`/`and`/`end` in sequence diagrams — use `together` / `sep` instead if errors occur
- `note right of` — supported, but position may vary
