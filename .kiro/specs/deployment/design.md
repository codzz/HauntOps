# Self-hosted deployment: design

- Compose services: postgres, api, worker, sandbox, web. Every published port binds to 127.0.0.1.
- Postgres 17 alpine, volume `hauntops_pgdata`, `pg_isready` health check. The API's session keys live in the `hauntops_api_keys` volume.
- The API applies EF Core migrations at startup. The worker and web wait on the API's `service_healthy`.
- The sandbox is only on the `sandbox-isolated` network (`internal: true`, gateway mode `isolated`, so neither the internet nor the Docker host is reachable), read-only with tmpfs scratch space, and has memory, CPU and process limits.
- API, worker and web drop all capabilities and set `no-new-privileges`; PostgreSQL sets `no-new-privileges`.
- `scripts/smoke-compose.ps1` creates `.env` with random secrets if needed, starts the stack and waits until every service is healthy. `scripts/e2e-fresh-install.ps1` runs the browser tests on a throwaway stack with its own project name, ports and volume.
- Backup: `pg_dump -Fc` inside the container, copied out with `docker compose cp`. Restore: drop and recreate the database, then `pg_restore`. Both are in `docs/operations.md` and were checked by restoring into a separate Compose project.
