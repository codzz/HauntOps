"""Writes the single Compose file that installs a release without the repository (docs/images.md).

It is made from docker-compose.yml and docker-compose.images.yml, so there is no second file to maintain. Differences:
the version is fixed, the three secrets are required, and nothing is mounted from the repository.

Usage: python3 scripts/make-install-file.py <version> <output file>
"""

import json
import re
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
REQUIRED_SETTINGS = ("POSTGRES_PASSWORD", "HAUNTOPS_SETUP_TOKEN", "HAUNTOPS_ENCRYPTION_KEY")
IN_THE_IMAGES = {"/demo", "/app/recordings"}
CADDYFILE = "/etc/caddy/Caddyfile"

HEADER = """\
# HauntOps {version}: everything Docker Compose needs to download and run it.
# How to install, upgrade and remove it: {docs}
#
# Needs Docker Engine 28 or later: older versions let the test sandbox reach services on this machine without a warning.
# Check with: docker version --format "{{{{.Server.Version}}}}"
# Needs Docker Compose 2.24 or later.
#
# Keep your settings in a file named .env in this folder, so an upgrade only replaces this file. It must hold
# POSTGRES_PASSWORD, HAUNTOPS_SETUP_TOKEN and HAUNTOPS_ENCRYPTION_KEY. All other settings are optional:
# https://github.com/codzz/HauntOps/blob/{ref}/.env.example
#
# HAUNTOPS_SANDBOX=light in .env downloads a smaller test sandbox, for .NET and Python projects only.
#
# Made by scripts/make-install-file.py.
"""


def read_stack() -> dict:
    """Both Compose files merged by Compose itself, with ${VARIABLES} left in place."""
    with tempfile.TemporaryDirectory() as folder:
        env_file = Path(folder) / "empty.env"  # so the .env of this checkout is not read
        env_file.touch()
        result = subprocess.run(
            ["docker", "compose", "--env-file", str(env_file), "--profile", "*", "-f", "docker-compose.yml",
             "-f", "docker-compose.images.yml", "config", "--no-interpolate", "--format", "json"],
            cwd=ROOT, capture_output=True, text=True, encoding="utf-8")
    if result.returncode != 0:
        sys.exit(f"docker compose config failed:\n{result.stderr}")
    return json.loads(result.stdout)


def fix_text(text: str, version: str, docs: str) -> str:
    """Fixes the version and makes the secrets required."""
    text = re.sub(r"\$\{HAUNTOPS_VERSION[^}]*\}", version, text)
    for name in REQUIRED_SETTINGS:
        text = re.sub(rf"\$\{{{name}(:[-?][^}}]*)?\}}", f"${{{name}:?Set {name} in .env, see {docs}}}", text)
    return text


def fix_all(value, version: str, docs: str):
    if isinstance(value, dict):
        return {key: fix_all(item, version, docs) for key, item in value.items()}
    if isinstance(value, list):
        return [fix_all(item, version, docs) for item in value]
    return fix_text(value, version, docs) if isinstance(value, str) else value


def install_service(name: str, service: dict) -> dict:
    """The service without anything from the repository. Stops on a mount or build this script does not know."""
    if service.get("build"):
        sys.exit(f"{name} has a build section: give it an image in docker-compose.images.yml.")
    volumes, configs = [], []
    for volume in service.get("volumes", []):
        if volume["type"] == "volume":
            volumes.append(f"{volume['source']}:{volume['target']}")
        elif volume["target"] == CADDYFILE:
            configs.append({"source": "caddyfile", "target": CADDYFILE})
        elif volume["target"] not in IN_THE_IMAGES:
            sys.exit(f"{name} mounts {volume['source']} at {volume['target']}, which a single file cannot provide. "
                     "Put it in the image, then add it to IN_THE_IMAGES.")
    rest = {key: value for key, value in service.items() if key not in ("image", "volumes", "networks")}
    return {
        "image": service["image"], **rest, "networks": list(service["networks"]),
        **({"volumes": volumes} if volumes else {}), **({"configs": configs} if configs else {}),
    }


def install_stack(stack: dict, version: str, docs: str) -> dict:
    # Compose adds names with this folder's name to networks and volumes; without them they follow the project's name.
    unnamed = {kind: {key: {k: v for k, v in (item or {}).items() if k != "name"} for key, item in stack[kind].items()}
               for kind in ("networks", "volumes")}
    caddyfile = (ROOT / "deploy" / "Caddyfile").read_text(encoding="utf-8")
    return {
        # Fixed, so moving or renaming the folder does not start an empty installation.
        "name": "hauntops",
        "services": {name: fix_all(install_service(name, service), version, docs) for name, service in stack["services"].items()},
        **unnamed,
        "configs": {"caddyfile": {"content": caddyfile.replace("$", "$$")}},
    }


def to_yaml(value, indent: str = "") -> str:
    """YAML for the plain data above. Strings are quoted as in JSON, which YAML reads the same way."""
    if isinstance(value, dict) and value:
        return "".join(f"\n{indent}{key}:{to_yaml(item, indent + '  ')}" for key, item in value.items())
    if isinstance(value, list) and value:
        return "".join(f"\n{indent}-{to_yaml(item, indent + '  ')}" for item in value)
    if isinstance(value, str) and "\n" in value:
        return " |" + "".join(f"\n{indent}{line}".rstrip() for line in value.splitlines())
    return " " + json.dumps(value, ensure_ascii=False)


def main() -> int:
    if len(sys.argv) != 3 or not re.fullmatch(r"\d+\.\d+\.\d+|test", sys.argv[1]):
        sys.exit(__doc__)
    version, output = sys.argv[1], Path(sys.argv[2])
    ref = "main" if version == "test" else f"v{version}"
    docs = f"https://github.com/codzz/HauntOps/blob/{ref}/docs/images.md"
    text = HEADER.format(version=version, docs=docs, ref=ref) + to_yaml(install_stack(read_stack(), version, docs)).lstrip("\n") + "\n"
    output.write_text(text, encoding="utf-8", newline="\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
