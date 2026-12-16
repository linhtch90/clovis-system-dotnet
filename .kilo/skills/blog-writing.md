# Skill: Clovis System — Blog Writing (Research-Quality)

This skill equips an AI agent to write research-quality blog posts for the Clovis System documentation.

## When to use

Use this skill whenever you need to:
- Write a new blog post in `docs/blog-series/`
- Edit an existing blog post
- Add diagrams to a blog post
- Add cross-references between blog posts

## Directory Structure

```
docs/blog-series/
├── 00-editorial-roadmap.md          # 30-post publication plan
├── 01-mastery-curriculum-and-staff-study-guide.md
├── series-1-building-microservices/     # 8 posts
├── series-2-fintech-architecture/       # 6 posts
├── series-3-dotnet10-deep-dive/         # 6 posts
├── series-4-performance-lab/            # 5 posts
└── series-5-production-hardening/       # 5 posts
```

## Blog Post Template

Each post must include:

```markdown
---
title: "Part N: Descriptive Title"
series: "Series X: Series Name"
tags: [.net10, topic1, topic2]
date: YYYY-MM-DD
---

## TL;DR

2-3 sentence summary of what the post covers and why it matters.

## 1. Problem Statement

The real-world problem this pattern/technology solves. Include failure modes and consequences.

## 2. Theoretical Foundations

The research, papers, or theory behind the solution. Cite sources (Little's Law, USL, CAP theorem, etc.).

## 3. Visual Model

![Diagram description](diagrams/<name>.svg)

Explanation of the diagram.

## 4. Complete .NET 10 Implementation

Compilable C# code with XML documentation on all public types.

## 5. Usage Example

How the code is used in a Clovis service.

## 6. Trade-Off Analysis

| Design Decision | Alternative | Why Chosen |
|-----------------|-------------|------------|

## 7. Production Considerations

Operational concerns, monitoring, tuning.

## 8. Further Reading

| Resource | Type | Relevance |
|----------|------|-----------|

## 9. Related Topics

Links to other blog posts and developer guides.

## What's Next

Link to the next post in the series.
```

## Required Elements

- **YAML frontmatter** with `title`, `series`, `tags`, `date`
- **TL;DR** section at the top
- **At least one SVG diagram** from `docs/diagrams/`
- **Compilable C# code** with `/// <summary>` XML documentation on public types
- **Trade-off analysis** table
- **Production considerations** section
- **Further reading** table with external references
- **Related topics** cross-references to other posts
- **What's Next** link to next post in series

## Diagram References

Reference diagrams using relative paths:

```markdown
![Diagram description](../../diagrams/<name>.svg)
```

## Quality Standards

- No hand-authored ASCII art diagrams — use PlantUML-generated SVGs
- All claims backed by benchmarks, theory, or production data
- Honest about trade-offs and limitations
- Each post links to a tagged commit for reproducibility
- Conventional commit message when publishing: `docs: <description>`
