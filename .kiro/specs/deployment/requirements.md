# Self-hosted deployment: requirements

## Introduction
One-command Docker Compose installation. Covers Task 1, parts of Task 2 and 5, and Task 11.

## Requirements

### R1 One command
- WHEN the user copies `.env.example` to `.env`, sets secrets and runs `docker compose up -d` THEN the stack SHALL start without installing other infrastructure.

### R2 Health and persistence
- Every service SHALL have a health check. PostgreSQL data SHALL persist in a named volume.

### R3 Secrets
- `.env.example` SHALL contain placeholders only. `.env` SHALL be git-ignored. Compose SHALL fail with a clear message if `POSTGRES_PASSWORD` is unset.

### R4 Profiles
- `HAUNTOPS_PROFILE=demo` SHALL seed clearly labelled demo data. `standard` SHALL NOT.

### R5 Operations docs
- Docs SHALL cover troubleshooting, PostgreSQL backup and restore, and what data leaves the host when a hosted model is used.
