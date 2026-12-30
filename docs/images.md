# Published images

HauntOps is published as four images. **You need all four, but you never download them one by one:** Docker Compose downloads them, and PostgreSQL, with one command.

| Image | What it does | Download (Intel/AMD) | Port on your machine | Run it alone? |
|---|---|---|---|---|
| `ghcr.io/codzz/hauntops-web` | The web app you open in the browser | 87 MB | 3000 | No |
| `ghcr.io/codzz/hauntops-api` | Accounts, projects, incidents, and the database schema | 105 MB | 8080 | No |
| `ghcr.io/codzz/hauntops-worker` | Runs the investigations | 158 MB | none | No |
| `ghcr.io/codzz/hauntops-sandbox` | Runs your repository's tests, without network access. [Optional](#leave-out-the-test-sandbox) | 1.1 GB, or 580 MB for the [light one](#choose-the-sandbox) | none | No |
| `postgres:17-alpine` | The database (the official PostgreSQL image) | 120 MB | 5432 | |

That is about 1.6 GB, measured with 0.7.1. **On ARM, 0.7.1 and earlier are about 4 GB to download**, because their ARM images were published uncompressed. Ports are open to your own machine only.

The images depend on each other: the web app needs the API, the API needs the database, and the worker needs all of them. Started alone with `docker run`, they stop or do nothing useful.

## Before you start

- **Docker Engine 28 or later.** Check with `docker version --format "{{.Server.Version}}"`. Older versions can start HauntOps **without a warning, while tests in the sandbox can reach services on your machine** ([why](operations.md#sandbox-network)).
- Docker Compose 2.24 or later. Check with `docker compose version`.
- About 7 GB of free disk, or about 5 GB with the [light sandbox](#choose-the-sandbox).
- Memory: on the demo (4 virtual CPUs), all five services together used about 0.4 GB while idle and about 0.7 GB at the peak of the C# investigation. While it runs tests, the sandbox may use up to 4 GB, and large projects need more than the demo.

You need no GitHub account and no `docker login`: the images are public.

## Install

Use bash on Linux, macOS or Git Bash, and PowerShell on Windows.

### 1. Get the file

One file is enough. Create an empty folder and download `docker-compose.yml` from the [latest release](https://github.com/codzz/HauntOps/releases/latest) into it. This works from 0.8.0 on; for an older version, see [Install 0.7.1 or 0.7.0](#install-071-or-070).

bash:

```bash
mkdir hauntops && cd hauntops
curl -fLO https://github.com/codzz/HauntOps/releases/latest/download/docker-compose.yml
```

PowerShell:

```powershell
mkdir hauntops; cd hauntops
Invoke-WebRequest -UseBasicParsing https://github.com/codzz/HauntOps/releases/latest/download/docker-compose.yml -OutFile docker-compose.yml
```

### 2. Create the secrets

This writes three random secrets to a file named `.env`. If `.env` already exists, it reports an error and changes nothing.

bash:

```bash
(
  set -C; umask 077
  cat > .env <<EOF
POSTGRES_PASSWORD=$(openssl rand -hex 24)
HAUNTOPS_SETUP_TOKEN=$(openssl rand -hex 32)
HAUNTOPS_ENCRYPTION_KEY=$(openssl rand -base64 32)
EOF
)
```

PowerShell:

```powershell
$bytes = New-Object byte[] 88
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$hex = [BitConverter]::ToString($bytes, 0, 56).Replace("-", "").ToLower()
@(
  "POSTGRES_PASSWORD=" + $hex.Substring(0, 48)
  "HAUNTOPS_SETUP_TOKEN=" + $hex.Substring(48)
  "HAUNTOPS_ENCRYPTION_KEY=" + [Convert]::ToBase64String($bytes, 56, 32)
) | Out-File .env -Encoding ascii -NoClobber
```

Keep `.env` private, and keep a copy with your backups. Without the encryption key, stored credentials cannot be read again.

### 3. Start it

```
docker compose up -d --wait
```

The first time, this downloads the images. For a smaller download, [choose the light sandbox](#choose-the-sandbox) first. When it returns, everything is running. `docker compose ps` shows each service as "healthy".

## First sign-in

Open http://127.0.0.1:3000.

- **Try the demo:** click **Explore the demo**. No password is needed. [What to click next](../README.md#try-it-in-five-minutes), from step 2.
- **Create your administrator:** open http://127.0.0.1:3000/setup and enter the `HAUNTOPS_SETUP_TOKEN` from `.env`.

For real work, add `HAUNTOPS_PROFILE=standard` to `.env` **before the first start**, so the demo account and its projects are never created.

## Settings

Add settings to `.env`, one per line, then run `docker compose up -d --wait` again. Common ones:

| Setting | Use |
|---|---|
| `WEB_PORT`, `API_PORT`, `POSTGRES_PORT` | Another port, when 3000, 8080 or 5432 is taken |
| `HAUNTOPS_PROFILE=standard` | No demo account or demo data |
| `HAUNTOPS_SANDBOX=light` | A smaller [test sandbox](#choose-the-sandbox), for .NET and Python projects only. From 0.8.2 on |
| `HAUNTOPS_PUBLIC_URL` | The address people use, for links in emails |

[.env.example](../.env.example) lists every setting, and [operations.md](operations.md#configuration) explains the important ones. The model is chosen in the web app under **Settings**.

[HTTPS](operations.md#serve-over-https), [database backups by hand](operations.md#back-up-the-database) and the other `docker compose` commands in operations.md work the same with the images. Leave out `--build`. With the single file, two things need a copy of the repository: the scripts in `scripts/`, and recording model runs (`HAUNTOPS_RECORD_RUNS`), because recordings would be lost when the container is replaced.

## Choose a version

The [releases page](https://github.com/codzz/HauntOps/releases) lists the versions. A version always means the same images. There is no `latest` tag, so an upgrade only happens when you ask for one.

The single file is made for one version. To get a certain one, download `docker-compose.yml` from that release instead of the latest.

### Install 0.7.1 or 0.7.0

These releases have no single file. They need a copy of the repository, because the Compose files and the demo data come from it:

```
git clone --branch v0.7.1 https://github.com/codzz/HauntOps.git hauntops
cd hauntops
```

[Create the secrets](#2-create-the-secrets), then also add these lines to `.env`. They choose the version and make every `docker compose` command use the images instead of building from source:

```
HAUNTOPS_VERSION=0.7.1
COMPOSE_PATH_SEPARATOR=:
COMPOSE_FILE=docker-compose.yml:docker-compose.images.yml
```

Then [start it](#3-start-it). The same three lines work in a copy of the repository at any later version.

## Upgrade

1. [Back up the database](operations.md#back-up-the-database) and `.env`. Read the [changelog](../CHANGELOG.md).
2. Get the new version:
   - **Single file:** keep the old `docker-compose.yml` under another name, and download the new one in its place.
   - **Repository:** `git fetch --tags`, `git checkout v<new version>`, and set `HAUNTOPS_VERSION` in `.env`.
3. Run `docker compose up -d --wait`.

Your data stays. The database is updated when the API starts.

**From a copy of the repository to the single file:** put the single file and your existing `.env` in a new folder, and remove `COMPOSE_FILE`, `COMPOSE_PATH_SEPARATOR` and `HAUNTOPS_VERSION` from that `.env`. The single file calls its project `hauntops`. If `docker compose ls -a` shows another name for your installation, add `COMPOSE_PROJECT_NAME=<that name>` to `.env`, or HauntOps starts empty. Then run step 3.

### Go back

An older version cannot use a database that a newer one has updated. Put the old `docker-compose.yml` back (or check out the old version and set `HAUNTOPS_VERSION`), then [restore the backup](operations.md#restore-the-database) you made before the upgrade.

## Choose the sandbox

The sandbox runs your repository's tests. There are two:

| | Runs tests for | Download (Intel/AMD) | On disk, as Docker shows it |
|---|---|---|---|
| **Full** (the default) | .NET, Python, Node, Go and Java | 1.1 GB | 4.0 GB |
| **Light** | .NET and Python | 580 MB | 2.1 GB |

If all your projects are .NET or Python, use the light one. It exists from version 0.8.2 on; earlier versions ignore the setting. Add this line to `.env`, then run `docker compose up -d --wait`:

```
HAUNTOPS_SANDBOX=light
```

- **To go back to the full sandbox,** remove the line and run the same command.
- **The full image stays on disk** after you change to the light one. `docker image ls` shows it, and `docker image rm` removes it.
- **With the light sandbox, Node, Go and Java projects still get an investigation, but their tests do not run.** The report says so, and the missing run counts neither for nor against a commit.

The light sandbox is a tag of the same package, for example `hauntops-sandbox:<version>-light`.

## Leave out the test sandbox

This saves 1.1 GB, or 580 MB with the light sandbox. Investigations then run no tests, so hypotheses are not checked against your code. Add this line to `.env`:

```
HAUNTOPS_SANDBOX_URL=
```

Then name the two services to start. The others they need start with them:

```
docker compose up -d --wait web worker
```

Use this command every time instead of the one in step 3. If the sandbox is already running, remove it with `docker compose rm -sf sandbox`.

## Remove HauntOps

- `docker compose down` removes the containers and keeps your data.
- `docker compose down -v` also deletes **all HauntOps data**. This cannot be undone.

To remove the four images afterwards, in bash or PowerShell:

```
docker image rm $(docker image ls -q "ghcr.io/codzz/hauntops-*")
```

Don't use `docker compose down --rmi all`: it also removes the PostgreSQL image, even while another project on the machine uses it.

## Check what you downloaded

Anyone can look at an image without downloading it:

```
docker buildx imagetools inspect ghcr.io/codzz/hauntops-api:0.8.1
```

This prints a digest that names exactly these contents, and the platforms (`linux/amd64` and `linux/arm64`). After the download, `docker image ls --digests` shows the same digest. The images are not signed. `docker image inspect` shows the commit an image was built from as `org.opencontainers.image.revision`.

## Troubleshooting

| Symptom | Fix |
|---|---|
| "Set POSTGRES_PASSWORD in .env" (or another secret) | `.env` is missing, is in another folder, or lacks that line. Do [step 2](#2-create-the-secrets) in the folder of `docker-compose.yml`. |
| The download of `docker-compose.yml` fails with 404 | That release has no single file. 0.7.1 and earlier have none: [install them](#install-071-or-070) from a copy of the repository. |
| "manifest unknown" or "not found" | That version has no images. Check `HAUNTOPS_VERSION`: no `v` in front. Images exist from 0.7.0 on. |
| "failed to resolve reference ... hauntops-sandbox:...: not found" | `HAUNTOPS_SANDBOX` has a wrong value, or the version is older than 0.8.2. Use `light`, in small letters, or remove the line. |
| "denied" or "unauthorized" | An old login is in the way. Run `docker logout ghcr.io` and try again. |
| "unknown gateway mode isolated" | Docker Engine is too old. Upgrade to 28 or later. |
| It builds from source instead of downloading | The images file is not used. Add the [three lines for a copy of the repository](#install-071-or-070). |
| The API logs `password authentication failed` | `.env` was created again, but the database still has the old password. Put the old `.env` back. If there is nothing to keep, start over with `docker compose down -v`, which deletes all HauntOps data. |

More in [operations.md](operations.md#troubleshooting).
