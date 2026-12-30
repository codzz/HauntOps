"""Checks the single install file that scripts/make-install-file.py writes, and the commands in docs/images.md that create
its secrets. Starts no containers; needs Docker Compose, bash and (for its own checks) PowerShell.

Usage: python3 scripts/test_install_file.py
"""

import base64
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
VERSION = "9.9.9"
SECRETS = {
    "POSTGRES_PASSWORD": "postgres-secret",
    "HAUNTOPS_SETUP_TOKEN": "setup-secret",
    "HAUNTOPS_ENCRYPTION_KEY": "encryption-secret",
}
# What the images hold themselves, or what the file carries inline, instead of a mount from the repository.
REPOSITORY_MOUNTS = {"/demo", "/app/recordings", "/etc/caddy/Caddyfile"}


def clean_env(**extra: str) -> dict[str, str]:
    """This environment without settings that would change what Compose reads."""
    kept = {k: v for k, v in os.environ.items() if not re.match(r"(COMPOSE|HAUNTOPS|POSTGRES)_", k)}
    return {**kept, **extra}


def run(*command: str, cwd: Path, env: dict[str, str] | None = None) -> subprocess.CompletedProcess:
    return subprocess.run(command, cwd=cwd, env=env or clean_env(), capture_output=True, text=True, encoding="utf-8")


def documented_command(language: str) -> str:
    """The one block of docs/images.md in this language that creates the secrets."""
    text = (ROOT / "docs" / "images.md").read_text(encoding="utf-8")
    blocks = re.findall(rf"^( *)```{language}\n(.*?)^ *```$", text, re.MULTILINE | re.DOTALL)
    found = [re.sub(rf"^{indent}", "", body, flags=re.MULTILINE) for indent, body in blocks if "HAUNTOPS_ENCRYPTION_KEY=" in body]
    assert len(found) == 1, f"docs/images.md needs exactly one {language} block that creates the secrets, found {len(found)}"
    return found[0]


class InstallFile(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="hauntops-install-")
        self.addCleanup(folder.cleanup)
        self.folder = Path(folder.name)
        self.file = self.folder / "docker-compose.yml"
        made = run(sys.executable, str(ROOT / "scripts" / "make-install-file.py"), VERSION, str(self.file), cwd=self.folder)
        self.assertEqual(made.returncode, 0, made.stderr)

    def config(self, *files: str, cwd: Path, **env: str) -> dict:
        args = [part for name in files for part in ("-f", name)]
        # An empty env file, so an .env in the repository is never read.
        empty = self.folder / "empty.env"
        empty.touch()
        result = run("docker", "compose", "--env-file", str(empty), "-p", "same", "--profile", "*", *args,
                     "config", "--format", "json", cwd=cwd, env=clean_env(**SECRETS, **env))
        self.assertEqual(result.returncode, 0, result.stderr)
        return json.loads(result.stdout)

    def test_runs_the_same_stack_as_the_repository(self):
        """Every option (limits, networks, health checks, ports, settings) matches, apart from mounts of repository files."""
        ours = self.config(cwd=self.folder)
        theirs = self.config("docker-compose.yml", "docker-compose.images.yml", cwd=ROOT, HAUNTOPS_VERSION=VERSION)
        for service in theirs["services"].values():
            kept = [v for v in service.get("volumes", []) if v["type"] != "bind"]
            removed = {v["target"] for v in service.get("volumes", []) if v["type"] == "bind"}
            self.assertLessEqual(removed, REPOSITORY_MOUNTS)
            service.pop("volumes", None)
            if kept:
                service["volumes"] = kept
        caddyfile = ours.pop("configs")["caddyfile"]["content"]
        self.assertEqual([c["target"] for c in ours["services"]["caddy"].pop("configs")], ["/etc/caddy/Caddyfile"])
        # `config` prints a literal $ as $$, so that its output can be used as a Compose file.
        self.assertEqual(caddyfile.replace("$$", "$"), (ROOT / "deploy" / "Caddyfile").read_text(encoding="utf-8"))
        self.assertEqual(ours, theirs)

    def test_needs_nothing_from_the_repository(self):
        text = self.file.read_text(encoding="utf-8")
        self.assertNotIn(str(ROOT), text)
        self.assertNotRegex(text, r"(?m)^\s*build:")
        self.assertNotRegex(text, r"[\"' ]\.{1,2}/")
        self.assertIn(f"hauntops}}-api:{VERSION}", text)
        self.assertIn("name: \"hauntops\"", text)

    def test_a_missing_secret_stops_the_start_and_says_what_to_do(self):
        for name in SECRETS:
            for value in (None, ""):
                env = clean_env(**{k: v for k, v in SECRETS.items() if k != name})
                if value is not None:
                    env[name] = value
                with self.subTest(name=name, value=value):
                    result = run("docker", "compose", "config", "--quiet", cwd=self.folder, env=env)
                    self.assertNotEqual(result.returncode, 0)
                    self.assertIn(f"Set {name} in .env", result.stderr)
                    self.assertIn("docs/images.md", result.stderr)

    def check_secrets(self, *shell: str):
        self.assertEqual((made := run(*shell, cwd=self.folder)).returncode, 0, made.stderr)
        content = (self.folder / ".env").read_bytes()
        values = dict(line.split("=", 1) for line in content.decode("ascii").splitlines())
        self.assertEqual(set(values), set(SECRETS))
        self.assertRegex(values["POSTGRES_PASSWORD"], r"^[0-9a-f]{48}$")
        self.assertRegex(values["HAUNTOPS_SETUP_TOKEN"], r"^[0-9a-f]{64}$")
        self.assertEqual(len(base64.b64decode(values["HAUNTOPS_ENCRYPTION_KEY"], validate=True)), 32)
        self.assertEqual(run("docker", "compose", "config", "--quiet", cwd=self.folder).returncode, 0)
        # Running it again must not replace the key that stored credentials were encrypted with.
        again = run(*shell, cwd=self.folder)
        self.assertRegex(again.stderr, "(?i)exist")
        self.assertEqual((self.folder / ".env").read_bytes(), content)

    def test_documented_bash_command_creates_the_secrets(self):
        self.check_secrets(shutil.which("bash"), "-c", documented_command("bash"))

    def test_the_readme_uses_the_same_commands(self):
        readme = (ROOT / "README.md").read_text(encoding="utf-8")
        for language in ("bash", "powershell"):
            with self.subTest(language=language):
                self.assertIn(documented_command(language) + "docker compose up -d --wait\n```", readme)

    def test_documented_powershell_command_creates_the_secrets(self):
        shells = [path for name in ("powershell", "pwsh") if (path := shutil.which(name))]
        if not shells:
            self.skipTest("PowerShell is not installed")
        for shell in shells:
            with self.subTest(shell=shell):
                (self.folder / ".env").unlink(missing_ok=True)
                self.check_secrets(shell, "-NoProfile", "-Command", documented_command("powershell"))


if __name__ == "__main__":
    unittest.main()
