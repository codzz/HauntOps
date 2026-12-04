# HauntOps product steering

HauntOps is an open-source, self-hostable AI incident investigation platform. It is an investigation layer, not a monitoring platform and not an autonomous fixer.

Authoritative source: `HauntOps_Final_Kiro_Project_Specification.md` in the repository root.

## Principles
1. Evidence before conclusions: every important finding points to a source.
2. Language agnostic: the core workflow never names a language, framework or demo fixture.
3. Simple install: Docker Compose plus PostgreSQL. No Redis, Qdrant or graph database in the first release.
4. Useful without integrations: a repository plus a manual incident must be investigable.
5. Honest uncertainty: report missing evidence, assumptions and limits.
6. Human-controlled actions: nothing external happens without a recorded approval.
7. Never present demo, recorded or simulated data as live evidence. Label it in the UI and in stored records.
8. Small increments: one task at a time, app runnable after each.

## Scope for the hackathon release
In: Milestones 0-2, discovery and analyzers for C#, TypeScript and Python, the GitHub repository adapter, a restricted test runner, and approved Jira and Slack actions (scope extended by the maintainer during the build).
Out: Java and Go analyzers, a GitLab adapter, Redis, Qdrant, graph databases.

## Terminology
- "Investigative score": a heuristic ranking value. Never call it a probability or confidence percentage.
- "Recorded run": output replayed from a stored real model run.
