"""
Runs the HauntOps benchmark: investigates every benchmark incident through the public API, grades the ranked
hypotheses against the answers (docs/benchmark.md) and writes the result table and the full transcripts.

    python benchmark/run.py --start --stop          # throwaway stack (compose project hauntops-bench), then remove it
    python benchmark/run.py --api http://127.0.0.1:28180   # a benchmark stack that is already running

Needs Python 3.11+, git and, with --start, Docker. Standard library only. All benchmark data is invented.
"""

from __future__ import annotations

import argparse
import json
import os
import secrets
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
from datetime import UTC, datetime
from http.cookiejar import CookieJar
from pathlib import Path
from typing import Any

from grade import FIRST, MISSED, TOP3, Answer, Grade, grade

ROOT = Path(__file__).resolve().parent.parent
SCENARIOS = ROOT / "benchmark" / "scenarios"
COMPOSE = ["docker", "compose", "-p", "hauntops-bench", "-f", str(ROOT / "docker-compose.yml"),
           "-f", str(ROOT / "benchmark" / "docker-compose.benchmark.yml")]
# Away from the defaults (3000/8080/5432), so a normal HauntOps stack can keep running.
PORTS = {"API_PORT": "28180", "POSTGRES_PORT": "25532", "WEB_PORT": "23180"}
TERMINAL = ("Completed", "Failed")


class Api:
    """A signed-in session as the demo user, which owns the benchmark projects."""

    def __init__(self, base: str) -> None:
        self.base = base.rstrip("/")
        self.opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(CookieJar()))

    def call(self, method: str, path: str, *, raw: bool = False) -> Any:
        request = urllib.request.Request(self.base + path, method=method, data=b"" if method == "POST" else None,
                                         headers={"Accept": "application/json"})
        with self.opener.open(request, timeout=60) as response:
            body = response.read().decode("utf-8")
        return body if raw else (json.loads(body) if body else None)

    def wait_until_healthy(self, seconds: int) -> None:
        deadline = time.monotonic() + seconds
        while True:
            try:
                if self.call("GET", "/health").get("status") == "healthy":
                    return
            except (urllib.error.URLError, OSError, ValueError):
                pass
            if time.monotonic() > deadline:
                raise SystemExit(f"The API at {self.base} did not become healthy in {seconds} s.")
            time.sleep(5)


def git(repo: Path, *args: str) -> str:
    return subprocess.run(["git", *args], cwd=repo, check=True, capture_output=True, text=True).stdout.strip()


def load_scenarios(only: set[str], number: int | None = None) -> list[dict[str, Any]]:
    found = []
    for folder in sorted(p for p in SCENARIOS.iterdir() if (p / "scenario.json").is_file()):
        scenario = json.loads((folder / "scenario.json").read_text(encoding="utf-8"))
        scenario = {"set": 1, **scenario, "folder": folder.name}
        if (not only or scenario["id"].upper() in only) and number in (None, scenario["set"]):
            found.append(scenario)
    if not found:
        raise SystemExit("No benchmark scenarios matched.")
    return found


def resolve_answers(scenarios: list[dict[str, Any]]) -> dict[str, Answer]:
    """Builds the scenario repositories the same way the worker does and finds each answer commit by its message."""
    answers: dict[str, Answer] = {}
    with tempfile.TemporaryDirectory(prefix="hauntops-bench-") as out:
        subprocess.run([sys.executable, str(ROOT / "demo" / "build_fixture_repos.py"), out, "--source", str(SCENARIOS)],
                       check=True, capture_output=True, text=True)
        for s in scenarios:
            kind, message = s["answer"]["kind"], s["answer"].get("commitMessage")
            sha = None
            if kind in ("commit", "deployment"):
                log = git(Path(out) / s["folder"], "log", "--format=%H %s")
                matches = [line.split(" ", 1)[0] for line in log.splitlines() if line.split(" ", 1)[1] == message]
                if len(matches) != 1:
                    raise SystemExit(f"{s['id']}: expected one commit named {message!r}, found {len(matches)}.")
                sha = matches[0]
            answers[s["id"]] = Answer(kind, sha, tuple(s["answer"].get("causeTerms", ())))
    return answers


def find_incidents(api: Api) -> dict[str, dict[str, Any]]:
    listing = api.call("GET", "/api/v1/incidents?source=demo&take=100")
    return {i["projectName"]: i for i in listing["items"]}


def investigate_all(api: Api, scenarios: list[dict[str, Any]], incidents: dict[str, dict[str, Any]]) -> dict[str, str]:
    started = {}
    for s in scenarios:
        incident = incidents.get(f"Benchmark {s['id']} (BENCHMARK DATA)")
        if incident is None:
            raise SystemExit(f"{s['id']}: the benchmark incident is not loaded. Is HAUNTOPS_BENCHMARK_DIR set on the API?")
        started[s["id"]] = api.call("POST", f"/api/v1/incidents/{incident['id']}/investigate")["id"]
        print(f"{s['id']}: investigation {started[s['id']]} queued", flush=True)
    return started


def wait_for(api: Api, investigation_id: str, deadline: float) -> dict[str, Any]:
    while True:
        state = api.call("GET", f"/api/v1/investigations/{investigation_id}")
        if state["status"] in TERMINAL or time.monotonic() > deadline:
            return state
        time.sleep(10)


def save_transcript(api: Api, folder: Path, incident_id: str, investigation: dict[str, Any]) -> list[dict[str, Any]]:
    folder.mkdir(parents=True, exist_ok=True)
    vid = investigation["id"]
    hypotheses = api.call("GET", f"/api/v1/investigations/{vid}/hypotheses")
    parts = {
        "investigation.json": investigation,
        "hypotheses.json": hypotheses,
        "evidence.json": api.call("GET", f"/api/v1/incidents/{incident_id}/evidence?investigationId={vid}"),
        "events.json": api.call("GET", f"/api/v1/investigations/{vid}/events"),
    }
    for name, data in parts.items():
        (folder / name).write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
    if investigation["status"] == "Completed":
        (folder / "report.md").write_text(api.call("GET", f"/api/v1/incidents/{incident_id}/report.md?investigationId={vid}",
                                                    raw=True), encoding="utf-8")
    return hypotheses


def summary_lines(rows: list[dict[str, Any]], meta: dict[str, Any]) -> list[str]:
    lines = [
        f"# Benchmark run {meta['date']}",
        "",
        f"HauntOps commit {meta['commit']}, API version {meta['version']}, model mode {meta['modelMode']}.",
    ]
    # The sets are never added up: each one answers a different question (docs/benchmark.md).
    numbers = sorted({row["set"] for row in rows})
    for number in numbers:
        lines += ["", f"## Set {number}"] if len(numbers) > 1 else []
        lines += _set_lines([row for row in rows if row["set"] == number])
    return lines


def _set_lines(rows: list[dict[str, Any]]) -> list[str]:
    total = len(rows)
    count = {r: sum(1 for row in rows if row["result"] == r) for r in (FIRST, TOP3, MISSED)}
    lines = [
        "",
        f"- First: {count[FIRST]} of {total}",
        f"- Top 3 (ranked second or third): {count[TOP3]} of {total}",
        f"- Missed: {count[MISSED]} of {total}",
        "",
        "| ID | Lang | Category | Rank | Result | Investigation |",
        "|---|---|---|---|---|---|",
    ]
    for r in rows:
        lines.append(f"| {r['id']} | {r['language']} | {r['category']} | {r['rank'] or ''} | {r['result']} | {r['status']} |")
    return lines


def compose(*args: str, env: dict[str, str]) -> None:
    subprocess.run([*COMPOSE, *args], cwd=ROOT, env=env, check=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--api", help="API address of a running benchmark stack. Default: the --start stack.")
    parser.add_argument("--start", action="store_true", help="Build and start a throwaway benchmark stack first.")
    parser.add_argument("--stop", action="store_true", help="Remove the throwaway stack and its data at the end.")
    parser.add_argument("--only", nargs="*", default=[], help="Scenario ids to run, for example B01 P03. Default: all.")
    parser.add_argument("--set", type=int, choices=(1, 2, 3), help="Run one incident set only. Default: all, with separate totals.")
    parser.add_argument("--out", default=str(ROOT / "benchmark-results"), help="Folder for results and transcripts.")
    parser.add_argument("--timeout-minutes", type=int, default=150, help="Time allowed for all investigations.")
    args = parser.parse_args()

    scenarios = load_scenarios({i.upper() for i in args.only}, args.set)
    answers = resolve_answers(scenarios)
    env = {**os.environ, **{k: os.environ.get(k, v) for k, v in PORTS.items()}}
    env.setdefault("POSTGRES_PASSWORD", secrets.token_hex(24))
    api = Api(args.api or f"http://127.0.0.1:{env['API_PORT']}")
    try:
        if args.start:
            compose("up", "-d", "--build", "--wait", "api", "worker", "sandbox", env=env)
        api.wait_until_healthy(600)
        api.call("POST", "/api/v1/auth/demo-login")
        config = api.call("GET", "/api/v1/config")
        meta = {"date": datetime.now(UTC).strftime("%Y-%m-%d %H:%M UTC"), "commit": git(ROOT, "rev-parse", "HEAD"),
                "version": config.get("version"), "modelMode": config.get("modelMode")}

        incidents = find_incidents(api)
        started = investigate_all(api, scenarios, incidents)
        deadline = time.monotonic() + args.timeout_minutes * 60
        out = Path(args.out)
        rows = []
        for s in scenarios:
            incident = incidents[f"Benchmark {s['id']} (BENCHMARK DATA)"]
            investigation = wait_for(api, started[s["id"]], deadline)
            hypotheses = save_transcript(api, out / "transcripts" / s["id"], incident["id"], investigation)
            result: Grade = grade(hypotheses, answers[s["id"]], investigation["status"] == "Completed")
            rows.append({"id": s["id"], "set": s["set"], "language": s["language"], "category": s["category"], "rank": result.rank,
                         "result": result.result, "status": investigation["status"], "investigationId": investigation["id"],
                         "answer": {"kind": answers[s["id"]].kind, "commit": answers[s["id"]].sha}})
            print(f"{s['id']}: {investigation['status']}, {result.result}", flush=True)

        (out / "results.json").write_text(json.dumps({**meta, "results": rows}, indent=2) + "\n", encoding="utf-8")
        (out / "results.md").write_text("\n".join(summary_lines(rows, meta)) + "\n", encoding="utf-8")
        print("\n".join(summary_lines(rows, meta)))
        return 0
    finally:
        if args.stop:
            compose("down", "-v", env=env)


if __name__ == "__main__":
    sys.exit(main())
