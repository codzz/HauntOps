#!/usr/bin/env bash
# Installs HauntOps from the single install file in an empty folder, with the commands of docs/images.md, and checks the
# demo, the sandbox network and HTTPS. Leaves the stack running and prints its folder. Used by .github/workflows/images.yml.
#
# Usage: scripts/check-install.sh <docker-compose.yml made by scripts/make-install-file.py>
# Next to another stack, choose a project name and ports first: COMPOSE_PROJECT_NAME, WEB_PORT, API_PORT, POSTGRES_PORT,
# HTTP_PORT and HTTPS_PORT. HAUNTOPS_SANDBOX=light checks the installation with the light sandbox.
set -euo pipefail
file="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
scripts="$(cd "$(dirname "$0")" && pwd)"
export COMPOSE_PROJECT_NAME="${COMPOSE_PROJECT_NAME:-hauntops}"
python="$(command -v python3 || command -v python)"

# New secrets cannot open an existing database, and this must never touch a real installation.
if [ -n "$(docker volume ls -q --filter "label=com.docker.compose.project=$COMPOSE_PROJECT_NAME")" ]; then
  echo "The project $COMPOSE_PROJECT_NAME already has data on this machine. Set COMPOSE_PROJECT_NAME to a new name." >&2
  exit 1
fi

folder="$(mktemp -d)"
cd "$folder"
echo "Installing in $folder"
cp "$file" docker-compose.yml
bash -c "$(cd "$scripts" && "$python" -c 'import test_install_file as t; print(t.documented_command("bash"))' | tr -d '\r')"
docker compose up -d --wait
docker compose ps --format 'table {{.Service}}\t{{.Image}}\t{{.Status}}'
"$python" "$scripts/check-images.py" "http://127.0.0.1:${WEB_PORT:-3000}"
bash "$scripts/sandbox-network-check.sh"
bash "$scripts/https-check.sh"
