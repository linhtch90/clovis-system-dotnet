# Architecture Diagrams

This directory contains PlantUML and Mermaid diagrams for the Clovis System architecture.

## Diagram Types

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

## Rendering

### PlantUML
```bash
# CLI
plantuml -tsvg diagrams/*.puml

# Docker
docker run --rm -v $(pwd):/data plantuml/plantuml -tsvg /data/diagrams/*.puml
```

### Mermaid
```bash
# VS Code: Mermaid Preview extension
# GitHub: Auto-renders in Markdown
# CLI: mmdc -i diagrams/data-flow.mmd -o diagrams/data-flow.svg
```

## CI Integration

Diagrams are validated in CI:
```yaml
- name: Validate PlantUML
  run: |
    docker run --rm -v $(pwd):/data plantuml/plantuml -checkonly /data/docs/diagrams/*.puml
```