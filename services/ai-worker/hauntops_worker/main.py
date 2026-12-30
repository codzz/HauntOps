"""Worker entry point: poll for jobs, keep the lease alive while processing, report health through a file."""

from __future__ import annotations

import logging
import signal
import subprocess
import sys
import threading
import time
from collections.abc import Callable
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

import psycopg

from hauntops_worker.config import Settings
from hauntops_worker.db import connect
from hauntops_worker.detection import DetectionLimits, claim_next_detection, run_cycle
from hauntops_worker.discovery import (
    ClaimedDiscovery,
    claim_next_discovery,
    fail_exhausted_discoveries,
    process_discovery,
    renew_discovery_lease,
)
from hauntops_worker.heartbeat import INTERVAL_SECONDS as HEARTBEAT_SECONDS
from hauntops_worker.heartbeat import beat, sandbox_reachable
from hauntops_worker.jobs import (
    ClaimedJob,
    claim_next,
    dead_letter_exhausted,
    renew_lease,
)
from hauntops_worker.maintenance import run_maintenance
from hauntops_worker.models import (
    LiveProvider,
    ModelProvider,
    ModelUnavailable,
    RecordingProvider,
    ReplayProvider,
    UnavailableProvider,
)
from hauntops_worker.models.stored import ProviderSource, mode_of
from hauntops_worker.processor import process_job
from hauntops_worker.secrets import config_for, credentials_for, load_key

log = logging.getLogger("hauntops.worker")

# Housekeeping (old live-update messages and log records) runs at most this often.
MAINTENANCE_INTERVAL_SECONDS = 3600


def build_provider(settings: Settings) -> ModelProvider:
    if settings.model_mode == "replay":
        provider = ReplayProvider(settings.recordings_dir)
        log.info("Model mode: replay (recorded runs only). %d recording(s) loaded from %s.",
                 provider.recording_count, settings.recordings_dir)
        return provider
    try:
        live = LiveProvider(provider=settings.live_provider, model=settings.live_model, endpoint=settings.live_endpoint,
                            api_key=settings.live_api_key, timeout_seconds=settings.model_timeout_seconds)
    except ModelUnavailable as ex:
        log.error("Live model mode is misconfigured: %s", ex)
        return UnavailableProvider(str(ex))
    log.info("Model mode: live (%s, model %s). Recording runs: %s.", settings.live_provider, settings.live_model, settings.record_runs)
    return RecordingProvider(live, settings.recordings_dir) if settings.record_runs else live


class Heartbeat:
    """Renews a lease on its own connection until stopped."""

    def __init__(self, settings: Settings, work: str, renew: Callable[[psycopg.Connection[Any]], bool]) -> None:
        self._settings = settings
        self._work = work
        self._renew = renew
        self._stop = threading.Event()
        self.lost = threading.Event()
        self._thread = threading.Thread(target=self._run, name=f"heartbeat-{work}", daemon=True)

    def __enter__(self) -> Heartbeat:
        self._thread.start()
        return self

    def __exit__(self, *_: Any) -> None:
        self._stop.set()
        self._thread.join(timeout=5)

    def _run(self) -> None:
        with connect(self._settings.database_url.get_secret_value()) as conn:
            while not self._stop.wait(self._settings.heartbeat_interval_seconds):
                try:
                    if not self._renew(conn):
                        log.warning("Lost the lease on %s.", self._work)
                        self.lost.set()
                        return
                    touch(self._settings.health_file)  # a long job is still a healthy worker
                except Exception:  # noqa: BLE001
                    log.exception("Lease renewal failed for %s.", self._work)


def job_heartbeat(settings: Settings, job: ClaimedJob) -> Heartbeat:
    return Heartbeat(settings, f"job {job.id}",
                     lambda conn: renew_lease(conn, job.id, settings.worker_id, settings.lease_seconds))


def run_discovery(conn: psycopg.Connection[Any], discovery: ClaimedDiscovery, settings: Settings, key: bytes | None) -> str:
    """Run one claimed discovery, renewing its lease so a slow repository is not read twice."""

    def renew(other: psycopg.Connection[Any]) -> bool:
        return renew_discovery_lease(other, discovery.id, settings.worker_id, settings.lease_seconds)

    with Heartbeat(settings, f"discovery {discovery.id}", renew):
        return process_discovery(conn, discovery, settings.worker_id, settings.repos_root,
                                 credentials_for(conn, discovery.project_id, key), settings.github_api_base,
                                 settings.allow_private_hosts, config_for(conn, discovery.project_id))


def touch(path: Path | None) -> None:
    if path is not None:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(str(time.time()), encoding="utf-8")


def build_demo_repositories(settings: Settings) -> None:
    """
    Build the demo fixture repositories (DEMO DATA), and the benchmark ones (BENCHMARK DATA) when benchmark_dir is set,
    from their committed snapshots. Deterministic, so rebuilding is safe.
    """
    if settings.demo_dir is None or settings.repos_root is None:
        return
    script = settings.demo_dir / "build_fixture_repos.py"
    if not script.is_file():
        log.warning("Demo fixture builder not found at %s; demo projects will report that their repository is unavailable.", script)
        return
    sources = [(settings.demo_dir, "Demo fixture repository (DEMO DATA)")]
    if settings.benchmark_dir is not None:
        sources.append((settings.benchmark_dir, "Benchmark repository (BENCHMARK DATA)"))
    for source, label in sources:
        try:
            proc = subprocess.run([sys.executable, str(script), str(settings.repos_root), "--source", str(source)],
                                  capture_output=True, text=True, timeout=300, check=True)
        except (subprocess.SubprocessError, OSError) as ex:
            log.error("Building repositories from %s failed: %s", source, ex)
            continue
        for line in proc.stdout.splitlines():
            log.info("%s built: %s", label, line)


def detection_limits(settings: Settings) -> DetectionLimits:
    """Installation caps for one detection cycle; lease and backoff follow the job settings."""
    return DetectionLimits(
        cycle_seconds=settings.detection_cycle_seconds,
        max_records=settings.detection_max_records,
        budget_seconds=settings.detection_cycle_budget_seconds,
        max_new_incidents=settings.detection_max_new_incidents,
        lease_seconds=settings.lease_seconds,
        backoff_base_seconds=settings.retry_backoff_base_seconds,
        backoff_max_seconds=settings.retry_backoff_max_seconds,
    )


def run_detection_step(conn: psycopg.Connection[Any], settings: Settings, limits: DetectionLimits) -> bool:
    """
    Claim one due project and run one bounded detection cycle. Returns False when no project was due.

    run_cycle records a failing project's error on its own status row and backs it off, so one project never stops
    the loop. A failure outside the cycle (the claim itself) is logged and treated as "nothing due"; a closed
    connection is re-raised so the outer loop reconnects. Creates no investigation or job.
    """
    try:
        claimed = claim_next_detection(conn, settings.worker_id, settings.lease_seconds)
        if claimed is None:
            return False
        result = run_cycle(conn, claimed, settings.worker_id, limits)
    except Exception:
        if conn.closed:
            raise
        log.exception("Detection step failed; continuing with the next poll.")
        conn.rollback()
        return False
    level = logging.INFO if (result.status != "completed" or result.incidents_opened or result.bursts_linked
                             or result.bursts_limited) else logging.DEBUG
    log.log(level, "Detection cycle for project %s: %s; %d record(s) scanned, %d incident(s) opened, %d burst(s) "
            "linked, %d not opened (limit), pending %s, look-back %s.", claimed.project_id, result.status,
            result.records_scanned, result.incidents_opened, result.bursts_linked, result.bursts_limited,
            result.pending, result.look_back_state)
    return True


def run(settings: Settings, stop: threading.Event) -> None:
    key = load_key(settings.encryption_key.get_secret_value() if settings.encryption_key else None)
    # Settings saved on the Settings page replace the environment's model; read before every job.
    providers = ProviderSource(environment=build_provider(settings), key=key, recordings_dir=settings.recordings_dir,
                               timeout_seconds=settings.model_timeout_seconds, record_runs=settings.record_runs)
    if key is None:
        log.warning("HAUNTOPS_ENCRYPTION_KEY is not set: integrations (for example GitHub repositories) cannot be used by this worker.")
    build_demo_repositories(settings)
    limits = detection_limits(settings)
    log.info("Worker %s started.", settings.worker_id)
    next_maintenance = 0.0
    next_heartbeat = 0.0
    started_at = datetime.now(UTC)
    while not stop.is_set():
        try:
            with connect(settings.database_url.get_secret_value()) as conn:
                while not stop.is_set():
                    touch(settings.health_file)
                    if (n := dead_letter_exhausted(conn)) > 0:
                        log.warning("Dead-lettered %d job(s) whose final attempt timed out.", n)
                    fail_exhausted_discoveries(conn)
                    if time.monotonic() >= next_heartbeat:
                        next_heartbeat = time.monotonic() + HEARTBEAT_SECONDS
                        beat(conn, worker_id=settings.worker_id, started_at=started_at,
                             model_mode=mode_of(providers.current(conn)), sandbox=sandbox_reachable(settings.sandbox_url))
                    if time.monotonic() >= next_maintenance:
                        next_maintenance = time.monotonic() + MAINTENANCE_INTERVAL_SECONDS
                        run_maintenance(conn, log_retention_days=settings.log_retention_days)
                    job = claim_next(conn, settings.worker_id, settings.lease_seconds)
                    if job is None:
                        discovery = claim_next_discovery(conn, settings.worker_id, settings.lease_seconds)
                        if discovery is None:
                            # One bounded cycle (budget <= 55 s), then back to the top: jobs are claimed first again.
                            if not run_detection_step(conn, settings, limits):
                                stop.wait(settings.poll_interval_seconds)
                            continue
                        log.info("Claimed discovery %s (attempt %d).", discovery.id, discovery.attempts)
                        log.info("Discovery %s finished: %s.", discovery.id, run_discovery(conn, discovery, settings, key))
                        continue
                    log.info("Claimed job %s (attempt %d of %d).", job.id, job.attempts, job.max_attempts)
                    provider = providers.for_project(conn, job.project_id)
                    with job_heartbeat(settings, job):
                        outcome = process_job(conn, job, provider, settings)
                    log.info("Job %s finished: %s.", job.id, outcome)
        except Exception:  # noqa: BLE001 - database outages: wait and reconnect
            log.exception("Worker loop error; reconnecting in 5 seconds.")
            stop.wait(5)


def configure_logging() -> None:
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(name)s %(message)s")
    # httpx logs the full address of every request at INFO. Some hold a credential: GitHub's download link for a private
    # repository carries a temporary token, and a model endpoint can hold a login. Failures are reported by the callers.
    for name in ("httpx", "httpcore"):
        logging.getLogger(name).setLevel(logging.WARNING)


def main() -> None:
    configure_logging()
    settings = Settings.from_env()
    stop = threading.Event()
    signal.signal(signal.SIGTERM, lambda *_: stop.set())
    signal.signal(signal.SIGINT, lambda *_: stop.set())
    run(settings, stop)
    log.info("Worker stopped.")


if __name__ == "__main__":
    main()
