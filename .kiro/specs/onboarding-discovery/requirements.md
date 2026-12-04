# Project onboarding and discovery: requirements

## Introduction
A project connects a repository, and HauntOps discovers what is in it before any incident happens. Covers Tasks 10, 11, 19 and the setup wizard in Task 21.

## Requirements

### R1 Repository sources
**User story:** As a project owner, I want to connect my repository read-only, so investigations can use the code.
- WHEN a project has a `https://github.com/<owner>/<repo>` URL and a saved GitHub token THEN the worker SHALL read the repository through the GitHub API with that token only.
- The worker SHALL NOT clone with credentials in the URL, write to the repository, or send the token to any host other than `api.github.com`.
- WHEN the repository is a demo fixture THEN it SHALL be built deterministically from committed snapshots and labelled DEMO DATA.
- WHEN a repository host is not supported THEN discovery SHALL say so instead of failing silently.

### R2 Discovery
- WHEN discovery runs THEN the system SHALL report languages, frameworks, build tools, test tools and modules, each with the file that shows it.
- Discovery SHALL run as a queued record claimed by the worker, and the UI SHALL show its stored state only.
- WHEN a detector fails THEN its results SHALL be listed as missing with the reason, and other detectors' results SHALL still be shown.

### R3 Language-agnostic analysis
- Analyzers SHALL implement one contract and report symbols with file, lines and qualified name.
- The release SHALL support C#, TypeScript and Python. An unsupported language SHALL be reported as a limitation.
- The core workflow SHALL NOT reference a language, framework or demo fixture by name.

### R4 Guided setup
- The setup wizard SHALL take a project from name to first incident in five steps: details, repository, discovery, optional log ingestion, summary.
- Every step after the first SHALL work on the saved project, so leaving half way leaves a usable project.
- The repository step SHALL explain the minimum GitHub token permissions (Contents and Metadata, read-only).
