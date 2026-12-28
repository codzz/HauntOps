"""
Code investigator over the demo fixture repositories and their simulated logs (DEMO DATA). Each fixture has a
red-herring commit and a suspect commit inside the look-back window; the investigator must rank the suspect first
and describe it as a correlation.
"""

from __future__ import annotations

import json
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

import jsonschema
import psycopg

from hauntops_worker.agents.code_investigator import added_files, changed_lines
from hauntops_worker.config import Settings
from hauntops_worker.jobs import claim_next
from hauntops_worker.models import ReplayProvider
from hauntops_worker.processor import process_job

from .conftest import CONTRACTS, FIXTURE_HEADS, REPO, insert_logs, one, seed_job

SCHEMA = json.loads((CONTRACTS / "code-investigator-output.schema.json").read_text(encoding="utf-8"))


def fixture_logs(fixture: str, start: str, end: str) -> list[dict[str, Any]]:
    records = []
    for line in (REPO / "demo" / fixture / "logs" / "app.jsonl").read_text(encoding="utf-8").splitlines():
        if not line.strip():
            continue
        r = json.loads(line)
        if start <= r["timestamp"] <= end:
            records.append({"at": r["timestamp"], "service": r["service"], "message": r["message"],
                            "level": r["level"].capitalize(), "request_id": r.get("requestId")})
    return records


def investigate_fixture(conn: psycopg.Connection[Any], settings: Settings, repos_root: Path, fixture: str,
                        occurred_at: datetime, log_start: str, log_end: str) -> dict[str, Any]:
    ids = seed_job(conn, occurred_at=occurred_at)
    with conn.transaction():
        conn.execute("UPDATE projects SET repository_kind = 'Local', repository_url = %s WHERE id = %s",
                     (f"local:{fixture}", ids["project"]))
    insert_logs(conn, ids["project"], fixture_logs(fixture, log_start, log_end))
    local = Settings.model_validate({**settings.model_dump(), "database_url": settings.database_url.get_secret_value(),
                                     "repos_root": repos_root})
    job = claim_next(conn, local.worker_id, local.lease_seconds)
    assert job is not None
    outcome = process_job(conn, job, ReplayProvider(local.recordings_dir), local)
    assert outcome == "succeeded", one(conn, "SELECT last_error FROM investigation_jobs WHERE id = %s", ids["job"])["last_error"]
    run = one(conn, "SELECT status, output FROM agent_runs WHERE investigation_id = %s AND agent_name = 'code_investigator'",
              ids["investigation"])
    return {"ids": ids, "run": run}


def evidence_rows(conn: psycopg.Connection[Any], investigation_id: Any) -> list[dict[str, Any]]:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("""SELECT * FROM evidence WHERE investigation_id = %s AND provider = 'code_investigator'
                       ORDER BY (metadata->>'rank')::int""", (investigation_id,))
        return list(cur.fetchall())


def test_python_traceback_leads_to_the_function_and_the_commit_that_changed_it(
    conn: psycopg.Connection[Any], settings: Settings, repos_root: Path,
) -> None:
    result = investigate_fixture(conn, settings, repos_root, "inventory-service", datetime(2026, 2, 6, 14, 30, tzinfo=UTC),
                                 "2026-02-06T14:00:00", "2026-02-06T15:00:00")
    output = result["run"]["output"]
    jsonschema.validate(output, SCHEMA)
    assert result["run"]["status"] == "Completed"
    assert output["repository"]["headCommit"] == FIXTURE_HEADS["inventory-service"]
    suspect = output["suspects"][0]
    assert suspect["qualifiedName"] == "inventory.reservations.reserve" and suspect["matchedBy"] == "file_and_line"
    assert suspect["changedBy"] == [FIXTURE_HEADS["inventory-service"]]
    assert output["commitsExamined"] == 3  # all three fixture commits are inside the 7-day look-back
    assert any("correlation" in f and "not proof of cause" in f for f in output["findings"])

    rows = evidence_rows(conn, result["ids"]["investigation"])
    # Suspect evidence first (mapping, then source), most recently changed suspect first; then commits.
    assert [r["type"] for r in rows[:2]] == ["Analyzer", "SourceFile"]
    assert "inventory.reservations.reserve" in rows[0]["title"]
    commits = [r for r in rows if r["type"] == "Commit"]
    assert commits[0]["metadata"]["commit"] == FIXTURE_HEADS["inventory-service"]  # the suspect commit ranks above the others
    assert commits[0]["metadata"]["touchesSuspects"] == ["inventory.reservations.reserve"]
    initial = commits[-1]
    assert initial["metadata"]["touchesSuspects"] == [] and initial["metadata"]["introducesSuspects"]
    assert 'item["warehouse"]' in rows[1]["excerpt"]
    assert all(r["origin"] == "Demo" and "Demo fixture data" in r["reliability_notes"] for r in rows)
    # The frame mapping cites the log evidence it came from, which belongs to the same investigation.
    log_ids = set(rows[0]["metadata"]["logEvidenceIds"])
    assert log_ids and all(one(conn, "SELECT type, investigation_id FROM evidence WHERE id = %s", i)["investigation_id"]
                           == result["ids"]["investigation"] for i in log_ids)


def test_dotnet_frame_leads_to_the_method_and_ranks_the_red_herring_commit_lower(
    conn: psycopg.Connection[Any], settings: Settings, repos_root: Path,
) -> None:
    result = investigate_fixture(conn, settings, repos_root, "sample-ecommerce", datetime(2026, 1, 15, 10, 0, tzinfo=UTC),
                                 "2026-01-15T09:30:00", "2026-01-15T10:30:00")
    output = result["run"]["output"]
    jsonschema.validate(output, SCHEMA)
    names = [s["qualifiedName"] for s in output["suspects"]]
    assert "OrderService.Mapping.OrderMapper.ToShippingAddress" in names
    suspect = next(s for s in output["suspects"] if s["qualifiedName"].endswith("ToShippingAddress"))
    assert suspect["matchedBy"] == "qualified_name" and suspect["changedBy"] == [FIXTURE_HEADS["sample-ecommerce"]]

    commits = [r for r in evidence_rows(conn, result["ids"]["investigation"]) if r["type"] == "Commit"]
    assert commits[0]["metadata"]["commit"] == FIXTURE_HEADS["sample-ecommerce"]
    assert commits[0]["metadata"]["touchesSuspects"] == ["OrderService.Mapping.OrderMapper.ToShippingAddress"]
    # The payment retry commit is in the window but touches no suspect symbol.
    other = [c for c in commits if "Retry card network" in c["title"]]
    assert other and other[0]["metadata"]["touchesSuspects"] == []


def test_without_log_evidence_commits_are_listed_and_the_gap_is_reported(
    conn: psycopg.Connection[Any], settings: Settings, repos_root: Path,
) -> None:
    result = investigate_fixture(conn, settings, repos_root, "inventory-service", datetime(2026, 2, 6, 14, 30, tzinfo=UTC),
                                 "1999-01-01", "1999-01-02")  # no logs at all
    output = result["run"]["output"]
    assert output["status"] == "completed" and output["suspects"] == [] and output["commitsExamined"] == 3
    assert any("No log evidence" in m for m in output["missingInformation"])


def test_unreadable_repository_is_reported_not_guessed(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn)
    with conn.transaction():
        conn.execute("UPDATE projects SET repository_kind = 'GitHub', repository_url = 'https://github.com/example/repo' WHERE id = %s",
                     (ids["project"],))
    job = claim_next(conn, settings.worker_id, settings.lease_seconds)
    assert job is not None
    # Without a token the repository is read anonymously; a closed local port stands in for an unreachable GitHub, so
    # the test never uses the network.
    offline = settings.model_copy(update={"github_api_base": "http://127.0.0.1:9"})
    assert process_job(conn, job, ReplayProvider(settings.recordings_dir), offline) == "succeeded"
    run = one(conn, "SELECT status, output FROM agent_runs WHERE investigation_id = %s AND agent_name = 'code_investigator'",
              ids["investigation"])
    assert run["status"] == "Unavailable" and "could not be reached" in run["output"]["limitations"][0]
    assert one(conn, "SELECT count(*) AS n FROM evidence WHERE investigation_id = %s AND provider = 'code_investigator'",
               ids["investigation"])["n"] == 0


def file_diff(path: str, *hunks: str) -> str:
    return f"diff --git a/{path} b/{path}\n--- a/{path}\n+++ b/{path}\n" + "".join(hunks)


def touches(diff: str, path: str, start: int, end: int) -> bool:
    """The investigator's own overlap test, for a symbol on lines start to end."""
    return any(a <= end and b >= start for a, b in changed_lines(diff)[path])


def test_changed_lines_counts_added_lines_in_every_file() -> None:
    diff = file_diff("src/a.py", "@@ -10,2 +10,3 @@ def f():\n one\n+two\n three\n", "@@ -40 +41 @@\n-y\n+z\n") + (
        "diff --git a/b.py b/b.py\nnew file mode 100644\n--- /dev/null\n+++ b/b.py\n@@ -0,0 +1,2 @@\n+1\n+2\n")
    assert changed_lines(diff) == {"src/a.py": [(11, 11), (41, 41)], "b.py": [(1, 2)]}
    assert added_files(diff) == {"b.py"}


def test_unchanged_lines_around_an_edit_are_not_changed() -> None:
    # The edit is on line 10. The method on lines 12 to 17 is only context, as in benchmark incident O04.
    diff = file_diff("Store.cs", "@@ -8,6 +8,6 @@\n {\n \n-    old\n+    new\n \n     public string Upload()\n     {\n")
    assert touches(diff, "Store.cs", 10, 10)
    assert not touches(diff, "Store.cs", 12, 17)


def test_a_comment_added_above_a_method_does_not_change_the_method() -> None:
    diff = file_diff("Store.cs", "@@ -4,3 +4,4 @@\n {\n+    // Explains the method.\n     public string Find()\n     {\n")
    assert not touches(diff, "Store.cs", 6, 10)


def test_removed_lines_change_the_method_they_were_in() -> None:
    diff = file_diff("Store.cs", "@@ -4,4 +4,3 @@\n void A()\n {\n-    connection.Close();\n }\n")
    assert touches(diff, "Store.cs", 4, 6)
    between = file_diff("Store.cs", "@@ -6,4 +6,2 @@\n }\n-\n-void Gone() { }\n void B()\n")
    assert not touches(between, "Store.cs", 4, 6)
    assert not touches(between, "Store.cs", 7, 9)


def test_a_removed_last_line_changes_a_python_function() -> None:
    # A Python function has no closing brace, so its new last line is the one before the removed line.
    diff = file_diff("a.py", "@@ -1,5 +1,4 @@\n def f(c):\n     c.run()\n-    c.close()\n \n x = 1\n")
    assert touches(diff, "a.py", 1, 2)
    after_the_function = file_diff("a.py", "@@ -1,4 +1,3 @@\n def f(c):\n     c.run()\n-x = 1\n y = 2\n")
    assert not touches(after_the_function, "a.py", 1, 2)


def test_changed_lines_that_look_like_diff_headers_are_still_lines() -> None:
    diff = file_diff("q.sql", "@@ -1,3 +1,3 @@\n a\n--- old note\n+++ b/new note\n c\n")
    assert changed_lines(diff) == {"q.sql": [(2, 2)]}


def test_a_cut_diff_reports_only_the_changes_it_shows() -> None:
    diff = file_diff("a.py", "@@ -1,9 +1,10 @@\n a\n+b\n c\n")
    assert changed_lines(diff) == {"a.py": [(2, 2)]}
    no_newline = file_diff("a.py", "@@ -1 +1 @@\n-a\n\\ No newline at end of file\n+b\n\\ No newline at end of file\n")
    assert changed_lines(no_newline) == {"a.py": [(1, 1)]}
