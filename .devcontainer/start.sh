#!/usr/bin/env bash
# Starts the HauntOps demo stack inside a GitHub Codespace. Runs on every start of the codespace.
set -euo pipefail
cd "$(dirname "$0")/.."

if [ -z "${CODESPACE_NAME:-}" ] || [ -z "${GITHUB_CODESPACES_PORT_FORWARDING_DOMAIN:-}" ]; then
  echo "Not running in a GitHub Codespace; use ./scripts/quickstart.sh instead." >&2
  exit 2
fi

url="https://${CODESPACE_NAME}-3000.${GITHUB_CODESPACES_PORT_FORWARDING_DOMAIN}"

# quickstart.sh creates .env with random secrets the first time. Seed it here first so the codespace settings are in it.
if [ ! -f .env ]; then
  cp .env.example .env
  sed -i \
    -e "s|CHANGE_ME_generate_a_long_random_password|$(openssl rand -hex 24)|" \
    -e "s|CHANGE_ME_generate_a_long_random_setup_token|$(openssl rand -hex 32)|" \
    -e "s|CHANGE_ME_generate_with_openssl_rand_base64_32|$(openssl rand -base64 32)|" .env
fi
# Codespaces serves the forwarded port over HTTPS at a fixed address for this codespace.
sed -i -e "s|^HAUNTOPS_PUBLIC_URL=.*|HAUNTOPS_PUBLIC_URL=${url}|" -e "s|^HAUNTOPS_SECURE_COOKIES=.*|HAUNTOPS_SECURE_COOKIES=true|" .env

./scripts/quickstart.sh

echo
echo "HauntOps is running at ${url}"
echo "Click 'Explore the demo' on the sign-in page."
echo
echo "Only you can open that address until you make the port public:"
echo "  Ports tab > right-click port 3000 (HauntOps) > Port Visibility > Public"
echo "Anyone with the address can then open the demo while this codespace runs. See docs/codespaces.md."
