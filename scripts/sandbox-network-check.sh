#!/usr/bin/env bash
# Checks the running stack: the worker reaches the test sandbox, and the sandbox reaches nothing that listens on the
# Docker host (IPv4). Starts a short-lived listener on a free port of the host, which answers nothing.
# COMPOSE_PROJECT and COMPOSE_ENV_FILE as in backup.sh.
set -euo pipefail
compose=(docker compose)
[ -n "${COMPOSE_PROJECT:-}" ] && compose+=(-p "$COMPOSE_PROJECT")
[ -n "${COMPOSE_ENV_FILE:-}" ] && compose+=(--env-file "$COMPOSE_ENV_FILE")

# Prints the port, then every IPv4 address of the host, including the gateway address of each Docker network.
listener='
import re, socket
server = socket.create_server(("0.0.0.0", 0))
trie = open("/proc/net/fib_trie").read()
addresses = set(re.findall(r"\|-- (\S+)\n\s+/32 host LOCAL", trie))
print(server.getsockname()[1], *sorted(a for a in addresses if not a.startswith("127.")), flush=True)
while True:
    server.accept()[0].close()
'
# Prints the addresses that accept a connection, or "none".
probe='
import socket, sys
def accepts(address):
    try:
        socket.create_connection((address, int(sys.argv[1])), timeout=3).close()
        return True
    except OSError:
        return False
print(*[a for a in sys.argv[2:] if accepts(a)] or ["none"])
'

sandbox="$("${compose[@]}" ps -q sandbox)"
[ -n "$sandbox" ] || { echo "The sandbox is not running." >&2; exit 1; }
"${compose[@]}" exec -T worker python -c \
  'import urllib.request; urllib.request.urlopen("http://sandbox:8090/health", timeout=5)' 2>/dev/null ||
  { echo "The worker does not reach the sandbox." >&2; exit 1; }

image="$(docker inspect --format '{{.Image}}' "$sandbox")"
id="$(docker run -d --rm --network host --read-only --cap-drop ALL "$image" python3 -c "$listener")"
trap 'docker rm -f "$id" >/dev/null 2>&1 || true' EXIT
for _ in $(seq 1 20); do
  read -r -a target <<<"$(docker logs "$id" 2>/dev/null)"
  [ "${#target[@]}" -ge 2 ] && break
  sleep 0.5
done
[ "${#target[@]}" -ge 2 ] || { echo "The test listener on the host did not start." >&2; exit 1; }

# The same probe from an ordinary network must succeed, or a blocked sandbox would prove nothing.
control="$(docker run --rm --network bridge --read-only --cap-drop ALL "$image" python3 -c "$probe" "${target[@]}")"
[ "$control" != none ] ||
  { echo "Cannot tell: the test listener is not reachable from an ordinary Docker network either (host firewall?)." >&2; exit 1; }

reached="$("${compose[@]}" exec -T sandbox python3 -c "$probe" "${target[@]}")"
[ "$reached" = none ] || {
  echo "The sandbox reaches the Docker host at $reached. See docs/operations.md#sandbox-network." >&2
  exit 1
}
echo "The worker reaches the sandbox, and the sandbox does not reach the Docker host (a container on an ordinary network does)."
