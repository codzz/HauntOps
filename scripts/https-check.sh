#!/usr/bin/env bash
# Starts the HTTPS profile (Caddy) on the current compose project and checks the app and the API through it.
# HTTPS_PORT (default 8443 here, so it needs no privileges) and HTTP_PORT (default 8081) choose the ports.
# COMPOSE_PROJECT and COMPOSE_ENV_FILE as in backup.sh.
set -euo pipefail
export HTTPS_PORT="${HTTPS_PORT:-8443}" HTTP_PORT="${HTTP_PORT:-8081}" HAUNTOPS_DOMAIN="${HAUNTOPS_DOMAIN:-localhost}"
compose=(docker compose)
[ -n "${COMPOSE_PROJECT:-}" ] && compose+=(-p "$COMPOSE_PROJECT")
[ -n "${COMPOSE_ENV_FILE:-}" ] && compose+=(--env-file "$COMPOSE_ENV_FILE")
"${compose[@]}" --profile https up -d caddy
base="https://localhost:$HTTPS_PORT"
for _ in $(seq 1 60); do
  # -k: the localhost certificate comes from Caddy's own local authority, which this machine does not trust.
  if curl -ksf -o /dev/null "$base/login"; then break; fi
  sleep 2
done
curl -ksf -o /dev/null "$base/login" || { echo "The app does not answer over HTTPS." >&2; exit 1; }
curl -ksf "$base/api/v1/config" >/dev/null || { echo "The API does not answer through the HTTPS proxy." >&2; exit 1; }
issuer="$(echo | openssl s_client -connect "localhost:$HTTPS_PORT" -servername "$HAUNTOPS_DOMAIN" 2>/dev/null | openssl x509 -noout -issuer 2>/dev/null || true)"
echo "HTTPS works at $base ($issuer)."
case "$issuer" in *Caddy*) ;; *) echo "Unexpected certificate issuer: $issuer" >&2; exit 1 ;; esac
