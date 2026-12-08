#!/usr/bin/env bash
# DESTROYS DATA. Checks that a backup restores: counts rows, backs up, wipes the database, adds a table a newer version
# could have, restores, and compares the counts, then waits for the API to answer again. For CI and throwaway stacks
# only: it refuses to run unless CI=true or HAUNTOPS_BACKUP_CHECK_DESTROYS_DATA=yes.
# COMPOSE_PROJECT, COMPOSE_ENV_FILE and API_URL (default http://127.0.0.1:8080) select the compose project.
set -euo pipefail
if [ "${CI:-}" != "true" ] && [ "${HAUNTOPS_BACKUP_CHECK_DESTROYS_DATA:-}" != "yes" ]; then
  echo "backup-check.sh wipes the database it checks. Run it only on a throwaway stack, with" >&2
  echo "HAUNTOPS_BACKUP_CHECK_DESTROYS_DATA=yes. To back up a real installation, use scripts/backup.sh." >&2
  exit 1
fi
here="$(cd "$(dirname "$0")" && pwd)"
api="${API_URL:-http://127.0.0.1:8080}"
compose=(docker compose)
[ -n "${COMPOSE_PROJECT:-}" ] && compose+=(-p "$COMPOSE_PROJECT")
[ -n "${COMPOSE_ENV_FILE:-}" ] && compose+=(--env-file "$COMPOSE_ENV_FILE")
sql() { "${compose[@]}" exec -T postgres sh -c "psql -tA -v ON_ERROR_STOP=1 -U \"\$POSTGRES_USER\" -d \"\$POSTGRES_DB\" -c \"$1\""; }
counts() { sql "SELECT (SELECT count(*) FROM users) || ' ' || (SELECT count(*) FROM projects) || ' ' || (SELECT count(*) FROM incidents) || ' ' || (SELECT count(*) FROM audit_events) || ' ' || (SELECT count(*) FROM incident_events)"; }

# Nothing writes while the counts are taken.
"${compose[@]}" stop api worker
before="$(counts)"
echo "Before: users projects incidents audit events = $before"
dir="$(mktemp -d)"
file="$("$here/backup.sh" "$dir" | tail -n 1)"
echo "Backup: $file ($(wc -c < "$file") bytes)"

# A newer version's table that references the backup's tables must not block the restore.
sql "CREATE TABLE added_after_backup (project_id uuid REFERENCES projects (id)); DELETE FROM incident_events;" >/dev/null
echo "Added a table the backup does not know and deleted rows."

"$here/restore.sh" "$file"
after="$(counts)"
[ "$(sql "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'added_after_backup'")" = "0" ]
echo "After:  users projects incidents audit events = $after"
if [ "$before" != "$after" ]; then echo "Row counts differ after the restore." >&2; exit 1; fi

for _ in $(seq 1 60); do
  if curl -fsS "$api/health" >/dev/null 2>&1; then echo "The API answers after the restore."; rm -rf "$dir"; exit 0; fi
  sleep 2
done
echo "The API did not come back after the restore." >&2
exit 1
