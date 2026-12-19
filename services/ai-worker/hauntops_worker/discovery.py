"""
Project discovery: find the languages, frameworks, build and test tools, manifests, entry points and modules of a
repository at the head of its default branch.

Records in project_discovery_records are claimed with FOR UPDATE SKIP LOCKED, like investigation jobs. The core here
is language-agnostic: all ecosystem knowledge comes from hauntops_worker.languages.
"""

from __future__ import annotations

import json
import logging
import uuid
from dataclasses import dataclass
from pathlib import Path
from typing import Any

import psycopg

from hauntops_worker.contracts.generated.discovery_result_schema import AnalysisSupportItem, DiscoveryResult
from hauntops_worker.analyzers import ANALYZERS
from hauntops_worker.languages import DETECTORS, Findings, RepoView, count_languages
from hauntops_worker.repos import Credentials, IntegrationConfig, RepositoryAdapter, RepositoryUnavailable, open_repository
from hauntops_worker.safety import redact, truncate

log = logging.getLogger("hauntops.discovery")

MAX_ATTEMPTS = 3
MAX_FILES = 20_000
MAX_MANIFEST_BYTES = 512_000


@dataclass(frozen=True)
class ClaimedDiscovery:
    id: uuid.UUID
    project_id: uuid.UUID
    attempts: int
    repository_kind: str
    repository_url: str | None
    default_branch: str


def claim_next_discovery(conn: psycopg.Connection[Any], worker_id: str, lease_seconds: int) -> ClaimedDiscovery | None:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """
            WITH next AS (
                SELECT id FROM project_discovery_records
                WHERE attempts < %(max)s
                  AND (status = 'Queued' OR (status = 'Running' AND lease_expires_at < now()))
                ORDER BY created_at
                FOR UPDATE SKIP LOCKED
                LIMIT 1
            )
            UPDATE project_discovery_records d
            SET status = 'Running', attempts = d.attempts + 1, locked_by = %(worker)s,
                lease_expires_at = now() + make_interval(secs => %(lease)s), started_at = COALESCE(d.started_at, now())
            FROM next
            WHERE d.id = next.id
            RETURNING d.id, d.project_id, d.attempts
            """,
            {"max": MAX_ATTEMPTS, "worker": worker_id, "lease": lease_seconds},
        )
        row = cur.fetchone()
        if row is None:
            return None
        cur.execute("SELECT repository_kind, repository_url, default_branch FROM projects WHERE id = %s", (row["project_id"],))
        project = cur.fetchone()
    if project is None:
        return None  # project deleted; the cascade removes the record
    return ClaimedDiscovery(row["id"], row["project_id"], row["attempts"], project["repository_kind"],
                            project["repository_url"], project["default_branch"])


def renew_discovery_lease(conn: psycopg.Connection[Any], record_id: uuid.UUID, worker_id: str, lease_seconds: int) -> bool:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """
            UPDATE project_discovery_records
            SET lease_expires_at = now() + make_interval(secs => %s)
            WHERE id = %s AND locked_by = %s AND status = 'Running'
            """,
            (lease_seconds, record_id, worker_id),
        )
        return cur.rowcount == 1


def discover(repo: RepositoryAdapter, branch: str) -> DiscoveryResult:
    """Run every detector over the head of `branch`. Pure function of the repository contents."""
    commit = repo.resolve(branch)
    tree = repo.list_files(commit, MAX_FILES)
    view = RepoView(files=tree.files, read=lambda path: repo.read_file(commit, path, MAX_MANIFEST_BYTES))

    merged = Findings()
    for detector in DETECTORS:
        try:
            found = detector.detect(view)
        except Exception as ex:  # noqa: BLE001 - one broken detector must not hide the others' results
            log.exception("Detector %s failed.", detector.name)
            merged.limitations.append(f"The {detector.name} detector failed ({type(ex).__name__}); its results are missing.")
            continue
        for name in ("frameworks", "build_tools", "test_frameworks", "manifests", "entry_points", "modules", "limitations"):
            getattr(merged, name).extend(getattr(found, name))

    languages = count_languages(tree.files)
    analyzers = {a.language: a for a in ANALYZERS}
    support = [
        AnalysisSupportItem(
            language=lang.name, supported=lang.name in analyzers,
            note=(f"{analyzers[lang.name].name} {analyzers[lang.name].version}: symbol index and stack-frame mapping."
                  if lang.name in analyzers else
                  "No code analyzer for this language yet. Investigations use commit history and diffs only."))
        for lang in languages
    ]
    limitations = list(merged.limitations)
    if tree.truncated:
        limitations.append(f"The repository has more than {MAX_FILES} files; only the first {MAX_FILES} were scanned.")
    if not languages:
        limitations.append("No source files in a recognised language were found.")
    limitations += [f"{s.language}: {s.note}" for s in support if not s.supported]

    return DiscoveryResult(
        schemaVersion=1, commit=commit, defaultBranch=branch, filesScanned=len(tree.files), truncated=tree.truncated,
        languages=languages, frameworks=_dedupe(merged.frameworks), buildTools=_dedupe(merged.build_tools),
        testFrameworks=_dedupe(merged.test_frameworks), dependencyManifests=merged.manifests,
        entryPoints=merged.entry_points, modules=merged.modules, analysisSupport=support, limitations=limitations,
    )


def _dedupe(items: list[Any]) -> list[Any]:
    """Merge detections with the same name and language, keeping every file that showed them."""
    merged: dict[tuple[str, str | None], Any] = {}
    for item in items:
        key = (item.name, item.language)
        if key in merged:
            known = {(d.path, d.rule) for d in merged[key].detectedBy}
            merged[key].detectedBy.extend(d for d in item.detectedBy if (d.path, d.rule) not in known)
        else:
            merged[key] = item.model_copy(deep=True)
    return list(merged.values())


def process_discovery(conn: psycopg.Connection[Any], record: ClaimedDiscovery, worker_id: str, repos_root: Path | None,
                      credentials: Credentials | None = None, github_api_base: str = "https://api.github.com",
                      allow_private: bool = False, integration_config: IntegrationConfig | None = None) -> str:
    try:
        repo = open_repository(record.repository_kind, record.repository_url, repos_root, credentials, github_api_base,
                               allow_private, integration_config)
        result = discover(repo, record.default_branch)
    except RepositoryUnavailable as ex:
        return _fail(conn, record, worker_id, str(ex), retry=False)
    except Exception as ex:  # noqa: BLE001
        log.exception("Discovery %s failed.", record.id)
        return _fail(conn, record, worker_id, f"{type(ex).__name__}: {ex}", retry=True)

    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """
            UPDATE project_discovery_records
            SET status = 'Completed', result = %s::jsonb, commit_sha = %s, error = NULL, completed_at = now(),
                locked_by = NULL, lease_expires_at = NULL
            WHERE id = %s AND locked_by = %s AND status = 'Running'
            """,
            (json.dumps(result.model_dump(mode="json")), result.commit, record.id, worker_id),
        )
        if cur.rowcount != 1:
            return "lease_lost"
        cur.execute("UPDATE projects SET last_discovery_at = now() WHERE id = %s", (record.project_id,))
    return "completed"


def _fail(conn: psycopg.Connection[Any], record: ClaimedDiscovery, worker_id: str, error: str, *, retry: bool) -> str:
    message = truncate(redact(error), 1000)
    again = retry and record.attempts < MAX_ATTEMPTS
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """
            UPDATE project_discovery_records
            SET status = %s, error = %s, locked_by = NULL, lease_expires_at = NULL,
                completed_at = CASE WHEN %s THEN NULL ELSE now() END
            WHERE id = %s AND locked_by = %s AND status = 'Running'
            """,
            ("Queued" if again else "Failed", message, again, record.id, worker_id),
        )
        if cur.rowcount != 1:
            return "lease_lost"
    return "retry" if again else "failed"


def fail_exhausted_discoveries(conn: psycopg.Connection[Any]) -> int:
    """Fail running records whose lease expired after their last allowed attempt (for example, a crashed worker)."""
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """
            UPDATE project_discovery_records
            SET status = 'Failed', locked_by = NULL, lease_expires_at = NULL, completed_at = now(),
                error = COALESCE(error, 'Worker stopped responding during the final attempt (lease expired).')
            WHERE status = 'Running' AND lease_expires_at < now() AND attempts >= %s
            """,
            (MAX_ATTEMPTS,),
        )
        return cur.rowcount
