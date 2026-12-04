# Operations

How to install, configure, back up, restore, upgrade and troubleshoot a HauntOps installation. Security settings are described in [security.md](security.md).

All commands run from the repository root. They work in bash, zsh and PowerShell unless a section says otherwise.

## Install

Requirements: Docker with Compose v2 (Docker Desktop on Windows and macOS), about 6 GB of free disk for images and build cache, and 4 GB of memory for Docker. Nothing else is installed on the host.

1. Create `.env` from the template and replace every `CHANGE_ME` value.

   bash:

   ```bash
   cp .env.example .env
   sed -i.bak \
     -e "s|CHANGE_ME_generate_a_long_random_password|$(openssl rand -hex 24)|" \
     -e "s|CHANGE_ME_generate_a_long_random_setup_token|$(openssl rand -hex 32)|" \
     -e "s|CHANGE_ME_generate_with_openssl_rand_base64_32|$(openssl rand -base64 32)|" .env && rm .env.bak
   ```

   PowerShell (Windows): `scripts/smoke-compose.ps1` creates `.env` with random values when it does not exist, then starts the stack and waits until every service is healthy:

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts/smoke-compose.ps1
   ```

2. Choose the profile in `.env`. `HAUNTOPS_PROFILE=demo` seeds demo projects and a passwordless demo account, all labelled DEMO DATA. Use `standard` for real work.
3. Start the stack and wait for it to be healthy:

   ```bash
   docker compose up -d --build --wait
   ```

4. Open http://127.0.0.1:3000/setup and create the first administrator with the value of `HAUNTOPS_SETUP_TOKEN`.

The first build takes several minutes: it builds the API, the worker, the web app and the sandbox image, which pre-restores test packages. Later starts take seconds.

## Configuration

Everything is set in `.env`; `.env.example` documents each value. The important ones:

| Variable | Purpose | Notes |
|---|---|---|
| `POSTGRES_PASSWORD` | Database password | Read by PostgreSQL only when its volume is first created. See [Changing the database password](#changing-the-database-password). |
| `HAUNTOPS_SETUP_TOKEN` | One-time token for `/setup` | Unused once an administrator exists. |
| `HAUNTOPS_ENCRYPTION_KEY` | Encrypts stored integration credentials and webhook secrets | 32 random bytes, base64. Back it up with the database. Changing it makes stored credentials unreadable. |
| `HAUNTOPS_PROFILE` | `demo` or `standard` | |
| `HAUNTOPS_MODEL_MODE` | `replay` (default, sends nothing) or `live` | Live mode also needs `HAUNTOPS_MODEL_NAME` and `HAUNTOPS_MODEL_API_KEY`. |
| `HAUNTOPS_SANDBOX_URL` | Where the worker runs repository tests | Set it to an empty value to never run tests. |
| `HAUNTOPS_SECURE_COOKIES` | Mark the session cookie `Secure` | Set to `true` behind HTTPS. |
| `POSTGRES_PORT`, `API_PORT`, `WEB_PORT` | Host ports, bound to `127.0.0.1` | Change them if another program already uses 5432, 8080 or 3000. |

After editing `.env`, apply it with `docker compose up -d`. Compose recreates only the services whose settings changed.

## What to back up

| What | Where | Why |
|---|---|---|
| The database | `hauntops_pgdata` volume | All projects, incidents, evidence, reports, approvals and the audit trail. |
| `.env` | repository root | Above all `HAUNTOPS_ENCRYPTION_KEY`. Without it, stored integration credentials and webhook secrets cannot be decrypted. Keep this file private. |
| Recorded model runs | `services/ai-worker/recordings/` | Only if you record live runs for replay. |
| Session keys (optional) | `hauntops_api_keys` volume | Losing them only signs everyone out. |

## Back up the database

The dump is written inside the container and then copied out, so binary output never passes through a shell redirect (Windows PowerShell 5.1 would corrupt it).

```bash
docker compose exec -T postgres sh -c 'pg_dump -U $POSTGRES_USER -d $POSTGRES_DB -Fc -f /tmp/hauntops.dump'
docker compose cp postgres:/tmp/hauntops.dump ./hauntops-backup.dump
docker compose exec -T postgres rm /tmp/hauntops.dump
```

The backup runs while HauntOps is in use. It is a consistent snapshot. `*.dump` files are git-ignored, but they contain all your incident data, so store them as carefully as `.env`.

## Restore the database

Restoring replaces everything in the database with the backup.

```bash
docker compose stop api worker web
docker compose cp ./hauntops-backup.dump postgres:/tmp/hauntops.dump
docker compose exec -T postgres sh -c 'dropdb -U $POSTGRES_USER --if-exists --force $POSTGRES_DB && createdb -U $POSTGRES_USER $POSTGRES_DB && pg_restore -U $POSTGRES_USER -d $POSTGRES_DB --no-owner --exit-on-error /tmp/hauntops.dump && rm /tmp/hauntops.dump'
docker compose start api worker web
```

Restore with the `.env` that belongs to the backup, or at least the same `HAUNTOPS_ENCRYPTION_KEY`. If the backup is from an older HauntOps version, the API applies the missing migrations when it starts.

These commands were checked by dumping a running installation and restoring into a separate Compose project. Every table compared (users, incidents, evidence, audit events, log records and the migration history) had the same row count afterwards, and the audit table's append-only trigger was still active.

## Upgrade

1. Back up the database and `.env` (see above).
2. Get the new version: `git pull`.
3. Compare `.env.example` with your `.env` and add any new settings. Missing settings use the defaults in `docker-compose.yml`.
4. Rebuild and restart: `docker compose up -d --build --wait`.

The API applies database migrations when it starts. The worker waits for the API to be healthy, so it never sees an old schema. Migrations only move forward. To go back to an older version, check out that version and restore the backup you made before upgrading.

Session keys are kept in a volume, so an upgrade normally keeps everyone signed in. An upgrade that changes how sessions are checked can sign everyone out once.

## Changing the database password

PostgreSQL reads `POSTGRES_PASSWORD` only when it creates its data volume. Changing the value in `.env` later does not change the password, and the API and worker then fail to connect. To change it, open `psql` in the container:

```bash
docker compose exec postgres sh -c 'psql -U $POSTGRES_USER -d $POSTGRES_DB'
```

At the `psql` prompt, type `\password hauntops` (your `POSTGRES_USER`), enter the new password twice, and quit with `\q`. Put the same value in `.env`, then run `docker compose up -d` so the API and worker use it.

## Logs and health

```bash
docker compose ps                     # every service shows "healthy" when it is ready
docker compose logs -f api worker     # follow the API and worker logs
docker compose logs --tail 100 web
```

Jobs that failed or used all their attempts are listed for administrators under **Settings → Open operations**, where they can be retried. The worker's error messages there are redacted.

## Remove HauntOps

`docker compose down` stops and removes the containers and keeps all data. `docker compose down -v` also deletes the database and session-key volumes, which permanently deletes all HauntOps data. Back up first.

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| `docker compose up` stops with "Set POSTGRES_PASSWORD in .env" | `.env` is missing or has no password. Create it as in [Install](#install). |
| A port is already allocated | Another program uses 5432, 8080 or 3000. Set `POSTGRES_PORT`, `API_PORT` or `WEB_PORT` in `.env`. |
| The API restarts and logs `password authentication failed` | `POSTGRES_PASSWORD` was changed after the first start. Put the old value back, or change the password as described above. |
| The API exits with "HAUNTOPS_ENCRYPTION_KEY must be 32 random bytes encoded as base64" | The key is malformed. Generate one with `openssl rand -base64 32`. If credentials are already stored, restore the original key instead. |
| Integrations say credentials cannot be stored | `HAUNTOPS_ENCRYPTION_KEY` is empty or still the placeholder. Set it and run `docker compose up -d`. |
| A connection test or approved action says the stored credential "cannot be decrypted with the current key" | The encryption key changed. Restore the old key, or save the credential again. Webhook alerts signed with a secret stored under the old key are refused with 401 until you create a new secret. |
| The API answers 429 | A rate limit was reached. Wait a minute. A sign-in for one account answers 429 for 15 minutes after 10 wrong passwords. Limits are listed in [security.md](security.md#rate-limits). |
| Triage says no recorded model run matches | Replay mode only replays recorded runs. This is expected without recordings. The other stages still work. See `services/ai-worker/recordings/README.md`. |
| The test runner stage takes minutes | The first .NET test run in the sandbox builds the repository from scratch. Later runs are faster. Set `HAUNTOPS_SANDBOX_URL=` (empty) to skip tests. |
| Builds fail with `ENOSPC`, "no space left on device", or a read-only file system, or images are corrupted (for example `ERR_INVALID_PACKAGE_CONFIG`) | Docker's disk is full. Free space with `docker builder prune -f --keep-storage 3gb` and `docker image prune -f`, then rebuild with `docker compose build --no-cache`. Docker Desktop on Windows keeps its disk in a `.vhdx` file on the system drive, which needs free space on that drive too. |
| Docker Desktop on Windows hangs ("Docker Desktop is unable to start") | Quit Docker Desktop, run `wsl --shutdown`, then start Docker Desktop again. A full system drive is a common cause (see the row above). |
| A service never becomes healthy | Run `docker compose logs <service>`. The worker is healthy only after it connects to the database and starts polling. The sandbox is healthy once its HTTP server answers. |
| Everyone is signed out after an upgrade | The session key volume was removed, or the upgrade changed how sessions are checked. Sign in again. |
