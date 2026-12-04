"""
Builds the demo fixture git repositories (DEMO DATA) from the commit snapshots in demo/*/history/.

Each history/NN-name/ folder holds the files a commit adds or changes, plus commit.json:
    {"message": "...", "author": "Name <email>", "date": "2026-01-15T09:40:00Z", "delete": ["old/path"]}

Author, committer and dates are fixed and file contents are written with LF line endings, so every build produces
the same commit ids on every machine. The repositories are real git history built for the demo; no real project or
person is involved.

Usage:  python demo/build_fixture_repos.py <output-dir> [--source demo]
Prints one line per fixture: "<name> <head commit>".
"""

from __future__ import annotations

import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

SOURCE = Path(__file__).resolve().parent


def git(repo: Path, *args: str, env: dict[str, str] | None = None) -> str:
    result = subprocess.run(
        ["git", "-c", "core.autocrlf=false", "-c", "init.defaultBranch=main", *args],
        cwd=repo, env=env, check=True, capture_output=True, text=True,
    )
    return result.stdout.strip()


def build(fixture: Path, out_root: Path) -> str:
    name = fixture.name
    target = out_root / name
    work = Path(tempfile.mkdtemp(prefix=f"fixture-{name}-"))
    try:
        git(work, "init", "--quiet")
        for step in sorted(p for p in (fixture / "history").iterdir() if p.is_dir()):
            meta = json.loads((step / "commit.json").read_text(encoding="utf-8"))
            for rel in meta.get("delete", []):
                (work / rel).unlink(missing_ok=True)
            for src in sorted(step.rglob("*")):
                if src.is_dir() or src.name == "commit.json":
                    continue
                dest = work / src.relative_to(step)
                dest.parent.mkdir(parents=True, exist_ok=True)
                text = src.read_text(encoding="utf-8").replace("\r\n", "\n")
                dest.write_bytes(text.encode("utf-8"))
            author_name, author_email = meta["author"].rsplit(" <", 1)
            env = {
                **os.environ,
                "GIT_AUTHOR_NAME": author_name, "GIT_AUTHOR_EMAIL": author_email.rstrip(">"),
                "GIT_COMMITTER_NAME": author_name, "GIT_COMMITTER_EMAIL": author_email.rstrip(">"),
                "GIT_AUTHOR_DATE": meta["date"], "GIT_COMMITTER_DATE": meta["date"],
            }
            git(work, "add", "--all")
            git(work, "-c", "commit.gpgsign=false", "commit", "--quiet", "--no-verify", "-m", meta["message"], env=env)
        head = git(work, "rev-parse", "HEAD")
        if target.exists():
            shutil.rmtree(target)
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.move(str(work), str(target))
        return head
    finally:
        if work.exists():
            shutil.rmtree(work, ignore_errors=True)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("output")
    parser.add_argument("--source", default=str(SOURCE))
    args = parser.parse_args()
    out = Path(args.output)
    for fixture in sorted(p for p in Path(args.source).iterdir() if (p / "history").is_dir()):
        print(fixture.name, build(fixture, out))
    return 0


if __name__ == "__main__":
    sys.exit(main())
