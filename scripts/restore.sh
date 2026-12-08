#!/usr/bin/env bash
# Restores a backup made by scripts/backup.sh into the running stack: scripts/restore.sh <file.sql.gz>
# Stops the API and the worker, replaces the whole database with the backup in one transaction (nothing changes if any
# statement fails), then starts them again. Use the .env the backup was made with (same HAUNTOPS_ENCRYPTION_KEY), and
# HauntOps images at least as new as the backup: an older API cannot use a newer schema.
# COMPOSE_PROJECT and COMPOSE_ENV_FILE as in backup.sh.
set -euo pipefail
file="${1:-}"
if [ -z "$file" ] || [ ! -f "$file" ]; then
  echo "Usage: scripts/restore.sh <backup.sql.gz>" >&2
  exit 1
fi
compose=(docker compose)
[ -n "${COMPOSE_PROJECT:-}" ] && compose+=(-p "$COMPOSE_PROJECT")
[ -n "${COMPOSE_ENV_FILE:-}" ] && compose+=(--env-file "$COMPOSE_ENV_FILE")
if [ -z "$("${compose[@]}" ps -q postgres 2>/dev/null)" ]; then
  echo "The postgres container of this compose project is not running." >&2
  exit 1
fi
gzip -t "$file"

"${compose[@]}" stop api worker
# Tables the backup does not know (from a newer version) would block its DROP statements, so the schema is emptied
# first, inside the same transaction as the restore.
if { echo "DROP SCHEMA public CASCADE; CREATE SCHEMA public;"; gunzip -c "$file"; } \
    | "${compose[@]}" exec -T postgres sh -c 'psql -v ON_ERROR_STOP=1 -q --single-transaction -U "$POSTGRES_USER" -d "$POSTGRES_DB"' >/dev/null; then
  "${compose[@]}" start api worker >/dev/null
  echo "Restored $file."
else
  echo "The restore failed and was rolled back: the database is as it was. The API and the worker are stopped;" >&2
  echo "start them again with: docker compose start api worker" >&2
  exit 1
fi
