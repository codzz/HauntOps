# Self-hosted deployment: design

- Compose services (added over time): postgres (Task 1), api (Task 2), worker (Task 5), web (Task 3 or 11).
- Postgres 17 alpine, bound to 127.0.0.1, volume `hauntops_pgdata`, `pg_isready` health check.
- API applies EF Core migrations at startup. Other services wait on `service_healthy`.
- `scripts/smoke-compose.ps1` starts the stack and waits for healthy status.
- Backup: `docker compose exec postgres pg_dump`. Restore: `psql` from the dump.
