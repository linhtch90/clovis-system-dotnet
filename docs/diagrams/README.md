# Architecture Diagrams

This directory contains PlantUML source files, Mermaid diagrams, and rendered **SVG** diagrams for the Clovis System architecture.

## Rendered SVG Diagrams (for blog posts and documentation)

| Diagram | Format | Description | Used In |
|---------|--------|-------------|---------|
| `littles-law.svg` | SVG | Little's Law: L = λ × W visual model | Series 4 · Part 2 |
| `usl-curve.svg` | SVG | Universal Scalability Law curve with sigma, kappa, retrograde | Series 4 · Part 2 |
| `idempotency-state-machine.svg` | SVG | Idempotency state machine (NOT EXISTS → IN_PROGRESS → SUCCESS → RECEIPT) | Series 1 · Part 6 |
| `transactional-outbox.svg` | SVG | Transactional outbox flow (single ACID transaction → relay → Kafka/DLQ) | Series 1 · Part 7 |
| `structured-concurrency.svg` | SVG | Structured concurrency with deadline cancellation | Series 3 · Part 1 |
| `channel-backpressure.svg` | SVG | Channel<T> bounded buffer with backpressure and micro-batching | Series 3 · Part 1 |
| `two-tier-cache.svg` | SVG | Two-tier near-cache: L1 MemoryCache → L2 Redis → Pub/Sub invalidation | Series 1 · Part 5 |
| `circuit-breaker.svg` | SVG | Circuit breaker state transitions (CLOSED → OPEN → HALF-OPEN) | Series 1 · Part 4 |
| `latency-budget.svg` | SVG | 15ms P99 latency budget decomposition | Series 2 · Part 2 |

## Source Files (for editing)

| Diagram | Format | Description |
|---------|--------|-------------|
| `system-context.puml` | PlantUML | C4 Level 1 - System Context |
| `container-diagram.puml` | PlantUML | C4 Level 2 - Container Diagram |
| `component-diagram.puml` | PlantUML | C4 Level 3 - Component Diagram |
| `sequence-checkout.puml` | PlantUML | Checkout flow sequence |
| `sequence-settlement.puml` | PlantUML | EOD settlement sequence |
| `deployment.puml` | PlantUML | Kubernetes deployment |
| `data-flow.mmd` | Mermaid | Data flow between stores |
| `latency-budget.mmd` | Mermaid | 15ms P99 budget breakdown |

## Rendering SVG from Source

### PlantUML → SVG
```bash
# CLI
plantuml -tsvg system-context.puml container-diagram.puml component-diagram.puml sequence-checkout.puml sequence-settlement.puml deployment.puml

# Docker
docker run --rm -v $(pwd):/data plantuml/plantuml -tsvg /data/*.puml
```

### Mermaid → SVG
```bash
# CLI
mmdc -i data-flow.mmd -o data-flow.svg
mmdc -i latency-budget.mmd -o latency-budget.svg

# Docker
docker run --rm -v $(pwd):/data minidocks/mmdc -i /data/data-flow.mmd -o /data/data-flow.svg
```

### Blog SVG diagrams
The SVG files used in blog posts (`littles-law.svg`, `usl-curve.svg`, etc.) are hand-authored for precise control over visual styling and are not generated from PlantUML/Mermaid source.

## CI Integration

```yaml
- name: Validate PlantUML
  run: |
    docker run --rm -v $(pwd):/data plantuml/plantuml -checkonly /data/docs/diagrams/*.puml
```