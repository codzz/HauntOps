#!/usr/bin/env bash
# Backs up the HauntOps database: scripts/backup.sh [directory]   (default ./backups)
# Writes hauntops-YYYYMMDD-HHMMSS.sql.gz with pg_dump inside the postgres container and keeps the newest BACKUP_KEEP
# files (default 14; from the environment, or else from the env file; at least 1). Also keep a copy of .env: the
# database's stored credentials can only be read with the same HAUNTOPS_ENCRYPTION_KEY.
# COMPOSE_PROJECT and COMPOSE_ENV_FILE select another compose project or env file.
set -euo pipefail
dir="${1:-./backups}"
env_file="${COMPOSE_ENV_FILE:-.env}"
if [ -z "${BACKUP_KEEP:-}" ] && [ -f "$env_file" ]; then
  BACKUP_KEEP="$(sed -n 's/^BACKUP_KEEP=\([0-9]*\).*/\1/p' "$env_file" | tail -n 1)"
fi
keep="${BACKUP_KEEP:-14}"
compose=(docker compose)
[ -n "${COMPOSE_PROJECT:-}" ] && compose+=(-p "$COMPOSE_PROJECT")
[ -n "${COMPOSE_ENV_FILE:-}" ] && compose+=(--env-file "$COMPOSE_ENV_FILE")

if [ -z "$("${compose[@]}" ps -q postgres 2>/dev/null)" ]; then
  echo "The postgres container of this compose project is not running." >&2
  exit 1
fi
case "$keep" in ''|*[!0-9]*) echo "BACKUP_KEEP must be a whole number of at least 1." >&2; exit 1 ;; esac
if [ "$keep" -lt 1 ]; then echo "BACKUP_KEEP must be at least 1 (the backup just made is always kept)." >&2; exit 1; fi

mkdir -p "$dir"
file="$dir/hauntops-$(date -u +%Y%m%d-%H%M%S).sql.gz"
trap 'rm -f -- "$file.part"' EXIT
# --clean --if-exists makes the dump restorable over an existing database. pipefail turns a pg_dump error into a failure.
"${compose[@]}" exec -T postgres sh -c 'pg_dump --clean --if-exists --no-owner -U "$POSTGRES_USER" -d "$POSTGRES_DB"' | gzip > "$file.part"
mv "$file.part" "$file"
echo "$file"

# Keep the newest $keep backups; never the one just written.
ls -1t "$dir"/hauntops-*.sql.gz 2>/dev/null | tail -n +"$((keep + 1))" | while read -r old; do
  [ "$old" = "$file" ] || rm -f -- "$old"
done
