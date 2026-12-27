#!/bin/sh
# Runs a command, and runs it again after a pause if it fails. Used only while the image is built: package registries
# sometimes refuse downloads for a while (429 Too Many Requests), above all on shared CI runners.
# Usage: retry.sh command [args...]    RETRY_DELAYS: seconds to wait before each further attempt.
attempt=1
for delay in ${RETRY_DELAYS:-15 30 60 120}; do
    "$@" && exit 0
    echo "retry.sh: attempt $attempt failed; trying again in ${delay}s: $*" >&2
    sleep "$delay"
    attempt=$((attempt + 1))
done
"$@"
code=$?
[ "$code" -eq 0 ] || echo "retry.sh: attempt $attempt failed; giving up: $*" >&2
exit "$code"
