# Operations

How to install, configure, back up, restore, upgrade and troubleshoot a HauntOps installation. Security settings are described in [security.md](security.md).

All commands run from the repository root. They work in bash, zsh and PowerShell unless a section says otherwise.

## Install

Requirements: Docker Engine 28 or later ([why](#sandbox-network)) with Compose 2.24 or later (Docker Desktop on Windows and macOS), and about 7 GB of free disk for images and build cache. Nothing else is installed on the host. For memory, see [Memory](#memory).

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

### Use the published images

You can download ready-made images for Intel/AMD and ARM instead of building them: see [images.md](images.md).

On published images, a plain `docker compose up` in a copy of the repository builds from source again, unless `COMPOSE_FILE` is set in `.env` as [images.md](images.md#install-071-or-070) shows. Without it, use both files in every command on this page: `docker compose -f docker-compose.yml -f docker-compose.images.yml ...`.

### Memory

On the demo (4 virtual CPUs), all five services together used about 0.4 GB while idle and about 0.7 GB at the peak of the C# investigation. While it runs tests, the sandbox may use up to 4 GB, and large projects need more than the demo. The 4 GB is a limit, not memory that is set aside: `mem_limit` of the `sandbox` service in `docker-compose.yml`.

No smallest machine has been tested, so there is no minimum to give you. `docker stats` shows what your installation uses.

## Configuration

Everything is set in `.env`; `.env.example` documents each value. The important ones:

| Variable | Purpose | Notes |
|---|---|---|
| `POSTGRES_PASSWORD` | Database password | Read by PostgreSQL only when its volume is first created. See [Changing the database password](#changing-the-database-password). |
| `HAUNTOPS_SETUP_TOKEN` | One-time token for `/setup` | Unused once an administrator exists. |
| `HAUNTOPS_ENCRYPTION_KEY` | Encrypts stored integration credentials, webhook secrets, model API keys and two-step sign-in secrets | 32 random bytes, base64. Back it up with the database. Changing it makes stored credentials unreadable, unless you follow [Changing the encryption key](#changing-the-encryption-key). |
| `HAUNTOPS_PROFILE` | `demo` or `standard` | |
| `HAUNTOPS_MODEL_MODE` | `replay` (default, calls no model) or `live` | Live mode also needs `HAUNTOPS_MODEL_NAME` and, except for a local server, `HAUNTOPS_MODEL_API_KEY`. A model chosen on the Settings page replaces these (see [Choosing the model](#choosing-the-model)). |
| `HAUNTOPS_LOG_RETENTION_DAYS` | Days before stored log records are deleted | Default 30; `0` keeps them forever. See [Data retention](#data-retention). |
| `HAUNTOPS_SANDBOX` | A smaller test sandbox | Set it to `light` for .NET and Python tests only, or leave it empty for the full sandbox ([sandbox.md](sandbox.md#full-or-light)). |
| `HAUNTOPS_SANDBOX_URL` | Where the worker runs repository tests | Set it to an empty value to never run tests. |
| `SANDBOX_MAX_CONCURRENT` | Test runs the sandbox executes at once | 1 to 8, default 1. Concurrent runs share one user and network; raise the sandbox's memory limit with it ([sandbox.md](sandbox.md#running-several-at-once)). |
| `HAUNTOPS_SECURE_COOKIES` | Mark the session cookie `Secure` | Set to `true` behind HTTPS. |
| `HAUNTOPS_PUBLIC_URL` | The address people use to open HauntOps | Needed for links in emails and invitations, and for single sign-on. |
| `HAUNTOPS_SMTP_*` | Email for password reset, invitations and email changes | Off while `HAUNTOPS_SMTP_HOST` is empty. See [accounts.md](accounts.md#email-smtp). |
| `HAUNTOPS_OIDC_*` | Single sign-on with OpenID Connect | Off while `HAUNTOPS_OIDC_AUTHORITY` is empty. See [accounts.md](accounts.md#single-sign-on-openid-connect). |
| `POSTGRES_PORT`, `API_PORT`, `WEB_PORT` | Host ports, bound to `127.0.0.1` | Change them if another program already uses 5432, 8080 or 3000. |

After editing `.env`, apply it with `docker compose up -d`. Compose recreates only the services whose settings changed.

## What to back up

| What | Where | Why |
|---|---|---|
| The database | `hauntops_pgdata` volume | All projects, incidents, evidence, reports, approvals and the audit trail. |
| `.env` | repository root | Above all `HAUNTOPS_ENCRYPTION_KEY`. Without it, stored integration credentials, webhook secrets, model API keys and two-step sign-in secrets cannot be decrypted. Keep this file private. |
| Recorded model runs | `services/ai-worker/recordings/` | Only if you record live runs for replay. |
| Session keys (optional) | `hauntops_api_keys` volume | Losing them only signs everyone out. |

## Back up the database

`scripts/backup.sh` writes a compressed dump and keeps the newest 14. `BACKUP_KEEP` in the environment or in `.env` changes that; it must be at least 1. It runs with Bash on Linux, macOS, WSL or Git Bash; Bash pipes the dump unchanged, unlike Windows PowerShell 5.1.

```bash
scripts/backup.sh ./backups      # prints ./backups/hauntops-20261208-021500.sql.gz
```

It uses `pg_dump --clean --if-exists` inside the postgres container while HauntOps keeps running. The dump is a consistent snapshot. CI checks it on every change with `scripts/backup-check.sh`. That script counts rows, backs up, wipes the database, restores, compares the counts and waits for the API to answer. It destroys the data it checks, so it refuses to run outside CI unless `HAUNTOPS_BACKUP_CHECK_DESTROYS_DATA=yes` is set. Never point it at a real installation.

To do the same by hand, without the script: the dump is written inside the container and then copied out, so binary output never passes through a shell redirect (Windows PowerShell 5.1 would corrupt it).

```bash
docker compose exec -T postgres sh -c 'pg_dump -U $POSTGRES_USER -d $POSTGRES_DB -Fc -f /tmp/hauntops.dump'
docker compose cp postgres:/tmp/hauntops.dump ./hauntops-backup.dump
docker compose exec -T postgres rm /tmp/hauntops.dump
```

The backup runs while HauntOps is in use. It is a consistent snapshot. `*.dump` files are git-ignored, but they contain all your incident data, so store them as carefully as `.env`.

## Restore the database

Restoring replaces everything in the database with the backup. With a backup from `scripts/backup.sh`:

```bash
scripts/restore.sh ./backups/hauntops-20261208-021500.sql.gz
```

It stops the API and the worker, then replaces the whole database in one transaction. If anything fails, the database stays as it was and the script tells you how to start the services again. Restore with HauntOps images at least as new as the backup: an older API cannot use a newer schema.

For a `.dump` file made by hand:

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

On published images, follow [images.md](images.md#upgrade) instead of steps 2 to 4.

The API applies database migrations when it starts. The worker waits for the API to be healthy, so it never sees an old schema. Migrations only move forward. To go back to an older version, check out that version and restore the backup you made before upgrading.

Session keys are kept in a volume, so an upgrade normally keeps everyone signed in. An upgrade that changes how sessions are checked can sign everyone out once.

## Sandbox network

The sandbox runs tests from the repositories you investigate, so it must not reach services on the machine that runs Docker. Its network uses the gateway mode `isolated` for that, which Docker Engine 28.0 introduced. `docker version` shows your version under "Server".

| Docker Engine | What happens |
|---|---|
| 28 or later | The sandbox reaches neither the internet nor the host. |
| 27 | `docker compose up` stops with "unknown gateway mode isolated". Upgrade Docker. |
| 26 or earlier | Docker ignores the setting without a warning. The stack starts, but the sandbox **can reach services that listen on the host**. Upgrade Docker, or set `HAUNTOPS_SANDBOX_URL=` (empty) so no tests run. `scripts/quickstart.sh` and `scripts/smoke-compose.ps1` refuse to start on these versions. |

If you started the stack on version 26 or earlier, recreate it after upgrading Docker: `docker compose down`, then `docker compose up -d --wait`. The data volumes are kept.

To check a running stack (bash; Git Bash on Windows): `./scripts/sandbox-network-check.sh`. It opens a port on the host for a few seconds and confirms that the sandbox cannot connect to it over IPv4.

Up to 0.7.0, the network was called `sandbox` and let the sandbox reach the host. The normal [upgrade](#upgrade) moves the worker and the sandbox to the new network, `sandbox-isolated`. The old one stays behind, unused. To remove it:

1. Run `docker network ls --filter label=com.docker.compose.network=sandbox`. It lists the networks of every Compose project on the machine that has one called `sandbox`.
2. Pick the one that starts with your project's name, for example `hauntops_sandbox`. `docker compose ls` shows the name.
3. Run `docker network rm <that network>`. Docker refuses while a container still uses it.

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

## System status

Administrators see **Settings → System status**: the API version, each worker that reported in the last day (version, model mode, last report), whether the test sandbox answers, the model in use and its last test, whether the encryption key is set, the job queue, and live updates that could not be delivered. A worker reports every 30 seconds between jobs, so during a long investigation it can look silent for a few minutes.

A live update that fails to reach the open pages is tried again after 2, 4, 8 seconds and so on, up to ten minutes apart. After 20 tries it counts as undeliverable. **Retry delivery** makes those due again (audited). The history itself is never lost: pages reload it from the database.

## Metrics

Set `HAUNTOPS_METRICS_TOKEN` in `.env` and run `docker compose up -d` to get Prometheus metrics from the API port. Without the token there is no endpoint.

```yaml
scrape_configs:
  - job_name: hauntops
    metrics_path: /metrics
    authorization:
      credentials: <HAUNTOPS_METRICS_TOKEN>
    static_configs:
      - targets: ["hauntops-host:8080"]   # API_PORT; bind it to an address Prometheus can reach
```

The metrics are read from the database when Prometheus scrapes, so they cover the worker and the queue too. They hold counts only, never names, titles or emails:

- `hauntops_jobs{status}`
- `hauntops_investigations{status}`
- `hauntops_incidents_open`
- `hauntops_outbox_pending`, `hauntops_outbox_undeliverable`
- `hauntops_workers_alive`, `hauntops_worker_heartbeat_age_seconds`
- `hauntops_model_calls_24h`, `hauntops_model_cost_24h`
- `hauntops_build_info{version}`

Useful alerts:

| Alert when | Means |
|---|---|
| `hauntops_workers_alive == 0` | No worker is running. |
| `hauntops_jobs{status="DeadLettered"} > 0` | A job used all its attempts and waits for a retry. |
| `hauntops_outbox_undeliverable > 0` | Live updates are not reaching the open pages. |

## Notifications

Everyone sees the bell at the top of the page:

- An investigation they started, or that belongs to an incident assigned to them, finished or failed.
- An approval waits for them (project owners).
- For administrators: a job used all its attempts.

The bell checks every 30 seconds. **Show browser notifications** in the bell also raises a browser notification while HauntOps is open in a tab. HauntOps does not send push notifications to closed browsers.

- **Email:** each person can turn on **Settings → Notifications → Also send them to me by email**. This needs SMTP (`HAUNTOPS_SMTP_*`).
- **Slack:** a project owner can turn on **Slack notifications** on the project page. They are then sent when an investigation finishes or fails, without an approval for each one. They go to the project's Slack integration and carry the incident title, the project and a link, never logs or findings.
- **Links:** emails and Slack messages link to `HAUNTOPS_PUBLIC_URL`.
- **Who gets notified:** only people who are still active members of the project when the event is processed.
- **Delivery:** email and Slack normally go out once, even with several API instances. A crash in the middle of sending can send one again. A failed send is tried again later (up to five times) without holding up the bell. Slack messages are escaped, so an incident title cannot ping a channel or hide a link.

## Choosing the model

Administrators choose the model provider on the Settings page: OpenAI, Anthropic, Azure OpenAI, Amazon Bedrock, Google Vertex AI, Google Gemini, OpenRouter, a local Ollama, or any server with an OpenAI-compatible `/chat/completions` endpoint (vLLM, LM Studio). Saving tests the model straight away with one small request. The key is encrypted with `HAUNTOPS_ENCRYPTION_KEY` and never shown again. The worker reads the setting before every job, so a change applies to the next investigation without a restart. **Use environment settings** deletes the saved setting and returns to the `HAUNTOPS_MODEL_*` values in `.env`. Fallback models, projects' own models, and usage and cost are described in [models.md](models.md).

A model running on the host is reachable from the containers as `http://host.docker.internal:<port>`, on Linux too (`docker-compose.yml` maps it). The connection test is sent by the API to the URL an administrator enters; only administrators can set it.

## Data retention

The worker deletes, at most once an hour:

- live-update messages a day after they were delivered (the history itself stays in the incident events), and
- stored log records `HAUNTOPS_LOG_RETENTION_DAYS` days after they arrived (default 30; `0` keeps them forever). Demo records are never deleted. Evidence keeps its own excerpt of the records it cites, so reports stay readable after the records are gone; the detection evidence panel no longer lists deleted records.

## More than one worker

Workers claim investigations, discovery runs and log detection with `FOR UPDATE SKIP LOCKED`, so several can share the queue:

```bash
docker compose up -d --scale worker=2
```

By default the test sandbox runs one test run at a time (`SANDBOX_MAX_CONCURRENT`). When two investigations reach their test stage together, the second one waits up to 5 minutes for its turn. After that it records "The sandbox is busy with other runs" as a limitation.

## Serve over HTTPS

HauntOps publishes plain HTTP on `127.0.0.1`. The `https` profile adds [Caddy](https://caddyserver.com) in front of the web container. Caddy obtains and renews certificates itself. Its ports 80 and 443 are open on every network interface; the other ports stay on `127.0.0.1`. The web container forwards `/api/*` (webhooks, log ingestion, OTLP) to the API, so one name is enough.

1. In `.env`, set:
   ```
   HAUNTOPS_DOMAIN=hauntops.example.com
   HAUNTOPS_SECURE_COOKIES=true
   HAUNTOPS_PUBLIC_URL=https://hauntops.example.com
   ```
   Ports 80 and 443 (`HTTP_PORT`, `HTTPS_PORT`) must reach this machine, and the name must point to it.
2. Start the stack with the profile:
   ```bash
   docker compose --profile https up -d
   ```
3. Point collectors and alert senders at `https://hauntops.example.com/api/v1/...`.

`HAUNTOPS_DOMAIN=localhost` (the default) uses Caddy's own local certificate authority, which browsers warn about until you trust it. That is useful for trying it out. CI starts this profile on every change and checks the app and the API through it (`scripts/https-check.sh`), with a localhost certificate. Getting a certificate for a public name was not part of that check.

Using your own proxy instead works too: send everything to `127.0.0.1:3000` and set the same two `HAUNTOPS_*` lines.

## Scheduled backups

On Linux, a crontab line for a nightly backup that keeps the newest 14 (adjust the folder):

```bash
15 2 * * * cd /opt/hauntops && scripts/backup.sh /opt/hauntops/backups >> /var/log/hauntops-backup.log 2>&1
```

On Windows, create a Task Scheduler task that runs `"C:\Program Files\Git\bin\bash.exe" scripts/backup.sh backups` in the HauntOps folder. Copy the backups and `.env` to another machine. A backup on the same disk does not survive a disk failure. The script itself is tested; the schedules are examples.

## Changing the encryption key

To replace `HAUNTOPS_ENCRYPTION_KEY` (for example after it may have leaked) without entering every credential again:

1. Back up the database and `.env`.
2. In `.env`, move the current value to `HAUNTOPS_ENCRYPTION_KEY_PREVIOUS=` and put a new key (`openssl rand -base64 32`) in `HAUNTOPS_ENCRYPTION_KEY=`.
3. Run `docker compose up -d`. On published images in a copy of the repository, run `docker compose -f docker-compose.yml -f docker-compose.images.yml up -d`, or the plain command builds from source ([why](#use-the-published-images)). When the API starts it re-encrypts every stored credential (integration credentials, webhook signing secrets, the model API key, model profile keys and two-step sign-in secrets) with the new key, and logs how many it moved. The installation audit trail records it as `encryption_key.rotated`.
4. Remove `HAUNTOPS_ENCRYPTION_KEY_PREVIOUS` from `.env` and run the same command again.

Credentials that neither key can read are left as they are and counted in the log; save those again on the Integrations or Settings page. If a two-step sign-in secret cannot be read, that person signs in with a recovery code, turns two-step sign-in off with another one and sets it up again. Without recovery codes, an administrator can turn it off for them ([accounts.md](accounts.md#two-step-sign-in-totp)).

## Remove HauntOps

`docker compose down` stops and removes the containers and keeps all data. `docker compose down -v` also deletes the database and session-key volumes, which permanently deletes all HauntOps data. Back up first.

If you upgraded from 0.7.0 or earlier, the old `sandbox` network stays behind. [Sandbox network](#sandbox-network) shows how to remove it.

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| `docker compose up` stops with "Set POSTGRES_PASSWORD in .env" | `.env` is missing or has no password. Create it as in [Install](#install). |
| `docker compose up` stops with "unknown gateway mode isolated" | Docker Engine is older than 28. Upgrade Docker ([Sandbox network](#sandbox-network)). |
| A port is already allocated | Another program uses 5432, 8080 or 3000. Set `POSTGRES_PORT`, `API_PORT` or `WEB_PORT` in `.env`. |
| The API restarts and logs `password authentication failed` | `POSTGRES_PASSWORD` was changed after the first start. Put the old value back, or change the password as described above. |
| The API exits with "HAUNTOPS_ENCRYPTION_KEY must be 32 random bytes encoded as base64" | The key is malformed. Generate one with `openssl rand -base64 32`. If credentials are already stored, restore the original key instead. |
| Integrations say credentials cannot be stored | `HAUNTOPS_ENCRYPTION_KEY` is empty or still the placeholder. Set it and run `docker compose up -d`. |
| A connection test or approved action says the stored credential "cannot be decrypted with the current key" | The encryption key changed. Restore the old key, or save the credential again. Webhook alerts signed with a secret stored under the old key are refused with 401 until you create a new secret. |
| The API answers 429 | A rate limit was reached. Wait a minute. A sign-in for one account answers 429 for 15 minutes after 10 wrong passwords. Limits are listed in [security.md](security.md#rate-limits). |
| Triage says no recorded model run matches | Replay mode only replays recorded runs. This is expected without recordings. The other stages still work. See `services/ai-worker/recordings/README.md`. |
| `target stage "..." could not be found` while building, or `hauntops-sandbox:...: not found` while downloading | `HAUNTOPS_SANDBOX` in `.env` has a wrong value. Use `light`, in small letters, or remove the line. |
| The report says "This sandbox has no Java" (or Node, or Go) | The light sandbox is in use. Remove `HAUNTOPS_SANDBOX` from `.env` and start again ([sandbox.md](sandbox.md#full-or-light)). |
| The test runner stage takes minutes | The first .NET test run in the sandbox builds the repository from scratch. Later runs are faster. Set `HAUNTOPS_SANDBOX_URL=` (empty) to skip tests. |
| Builds fail with `ENOSPC`, "no space left on device", or a read-only file system, or images are corrupted (for example `ERR_INVALID_PACKAGE_CONFIG`) | Docker's disk is full. Free space with `docker builder prune -f --keep-storage 3gb` and `docker image prune -f`, then rebuild with `docker compose build --no-cache`. Docker Desktop on Windows keeps its disk in a `.vhdx` file on the system drive, which needs free space on that drive too. |
| Docker Desktop on Windows hangs ("Docker Desktop is unable to start") | Quit Docker Desktop, run `wsl --shutdown`, then start Docker Desktop again. A full system drive is a common cause (see the row above). |
| A service never becomes healthy | Run `docker compose logs <service>`. The worker is healthy only after it connects to the database and starts polling. The sandbox is healthy once its HTTP server answers. |
| Everyone is signed out after an upgrade | The session key volume was removed, or the upgrade changed how sessions are checked. Sign in again. |
