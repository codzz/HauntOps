#!/usr/bin/env bash
# Starts HauntOps with the demo profile. Creates .env with random secrets the first time.
# Usage: ./scripts/quickstart.sh   (Windows: powershell -ExecutionPolicy Bypass -File scripts/smoke-compose.ps1)
set -euo pipefail
cd "$(dirname "$0")/.."

command -v docker >/dev/null 2>&1 || { echo "Docker with Compose v2 is required: https://docs.docker.com/get-docker/" >&2; exit 2; }
# Older versions ignore the setting that keeps the test sandbox away from the host (docs/operations.md#sandbox-network).
engine=$(docker version --format '{{.Server.Version}}') || { echo "Docker is not running." >&2; exit 2; }
[[ ! "${engine%%.*}" =~ ^[0-9]+$ || "${engine%%.*}" -ge 28 ]] ||
  { echo "Docker Engine 28 or later is required, but this is $engine. See docs/operations.md#sandbox-network." >&2; exit 2; }

if [ ! -f .env ]; then
  command -v openssl >/dev/null 2>&1 || { echo "openssl is required to generate the secrets in .env." >&2; exit 2; }
  cp .env.example .env
  # -i.bak works with both GNU and BSD (macOS) sed.
  sed -i.bak \
    -e "s|CHANGE_ME_generate_a_long_random_password|$(openssl rand -hex 24)|" \
    -e "s|CHANGE_ME_generate_a_long_random_setup_token|$(openssl rand -hex 32)|" \
    -e "s|CHANGE_ME_generate_with_openssl_rand_base64_32|$(openssl rand -base64 32)|" .env
  rm -f .env.bak
  echo "Created .env with random secrets."
fi

echo "Building and starting the stack. The first build takes a few minutes."
docker compose up -d --build --wait

port=$(grep -E '^WEB_PORT=' .env | cut -d= -f2)
echo
echo "HauntOps is running: http://127.0.0.1:${port:-3000}"
echo "Click 'Explore the demo' on the sign-in page."
