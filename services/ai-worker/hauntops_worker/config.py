"""Worker settings, read from environment variables. Secrets are held as SecretStr and never logged."""

from __future__ import annotations

import os
import socket
from pathlib import Path
from typing import Literal

from pydantic import BaseModel, Field, SecretStr

_DEFAULT_RECORDINGS = Path(__file__).resolve().parent.parent / "recordings"


class Settings(BaseModel):
    database_url: SecretStr
    model_mode: Literal["replay", "live"] = "replay"
    recordings_dir: Path = _DEFAULT_RECORDINGS
    # When true in live mode, every model call is also saved as a recording for later replay.
    record_runs: bool = False

    live_provider: str = "openai-compatible"
    live_model: str = ""
    # None means the provider's own address. Never fill in one provider's address here: the key would go to it.
    live_endpoint: str | None = None
    live_api_key: SecretStr | None = None

    worker_id: str = Field(default_factory=lambda: f"{socket.gethostname()}-{os.getpid()}")
    poll_interval_seconds: float = Field(default=2.0, gt=0)
    lease_seconds: int = Field(default=60, ge=5)
    heartbeat_interval_seconds: float = Field(default=15.0, gt=0)
    job_timeout_seconds: int = Field(default=600, ge=1)
    max_graph_iterations: int = Field(default=10, ge=1)
    model_timeout_seconds: float = Field(default=60.0, gt=0)
    max_output_tokens: int = Field(default=1500, ge=1, le=32000)
    max_validation_retries: int = Field(default=2, ge=0, le=5)
    retry_backoff_base_seconds: int = Field(default=10, ge=0)
    retry_backoff_max_seconds: int = Field(default=300, ge=0)
    health_file: Path | None = None
    # Root folder for "local:<name>" repositories. Only the demo profile sets local repositories up.
    repos_root: Path | None = None
    # Demo fixtures (DEMO DATA). When set, fixture repositories are built from <demo_dir>/*/history into repos_root.
    demo_dir: Path | None = None
    # Benchmark scenarios (BENCHMARK DATA). When set with demo_dir, their repositories are built into repos_root too.
    benchmark_dir: Path | None = None
    # Test sandbox base URL on the internal network. Unset means no tests are ever run.
    sandbox_url: str | None = None
    # Longer than the sandbox's queue wait (300 s) plus its run limit (240 s), so a queued run is not reported as unreachable.
    sandbox_timeout_seconds: float = Field(default=600.0, gt=0)
    # Same key as the API; decrypts integration credentials (GitHub). None means integrations cannot be used.
    encryption_key: SecretStr | None = None
    github_api_base: str = "https://api.github.com"
    allow_private_hosts: bool = False
    # Log detector (incidents from stored logs). Per-project settings live in the database; these are installation caps.
    detection_cycle_seconds: int = Field(default=60, ge=1, le=3600)
    detection_max_records: int = Field(default=20_000, ge=1, le=1_000_000)
    # Kept under the 60 s health-check window: the loop touches the health file between cycles.
    detection_cycle_budget_seconds: float = Field(default=30.0, gt=0, le=55)
    detection_max_new_incidents: int = Field(default=10, ge=1, le=1000)
    # Stored log records older than this (by ingestion time) are deleted; 0 keeps them forever. Demo records are kept.
    log_retention_days: int = Field(default=30, ge=0, le=3650)

    @classmethod
    def from_env(cls) -> Settings:
        env = os.environ
        url = env.get("HAUNTOPS_DATABASE_URL")
        if not url:
            raise SystemExit("HAUNTOPS_DATABASE_URL is not set (see .env.example).")
        values: dict[str, object] = {
            "database_url": url,
            "model_mode": env.get("HAUNTOPS_MODEL_MODE", "replay").strip().lower(),
            "record_runs": env.get("HAUNTOPS_RECORD_RUNS", "false").strip().lower() == "true",
            "live_provider": env.get("HAUNTOPS_MODEL_PROVIDER", "").strip() or "openai-compatible",
            "live_model": env.get("HAUNTOPS_MODEL_NAME", ""),
            "live_endpoint": env.get("HAUNTOPS_MODEL_ENDPOINT", "").strip() or None,
            "live_api_key": env.get("HAUNTOPS_MODEL_API_KEY") or None,
        }
        if env.get("HAUNTOPS_RECORDINGS_DIR"):
            values["recordings_dir"] = Path(env["HAUNTOPS_RECORDINGS_DIR"])
        if env.get("HAUNTOPS_WORKER_HEALTH_FILE"):
            values["health_file"] = Path(env["HAUNTOPS_WORKER_HEALTH_FILE"])
        if env.get("HAUNTOPS_REPOS_ROOT"):
            values["repos_root"] = Path(env["HAUNTOPS_REPOS_ROOT"])
        if env.get("HAUNTOPS_ENCRYPTION_KEY"):
            values["encryption_key"] = env["HAUNTOPS_ENCRYPTION_KEY"]
        if env.get("HAUNTOPS_GITHUB_API_BASE"):
            values["github_api_base"] = env["HAUNTOPS_GITHUB_API_BASE"].rstrip("/")
        if env.get("HAUNTOPS_ALLOW_PRIVATE_HOSTS"):
            values["allow_private_hosts"] = env["HAUNTOPS_ALLOW_PRIVATE_HOSTS"].strip().lower() == "true"
        if env.get("HAUNTOPS_SANDBOX_URL"):
            values["sandbox_url"] = env["HAUNTOPS_SANDBOX_URL"].strip()
        if env.get("HAUNTOPS_DEMO_DIR"):
            values["demo_dir"] = Path(env["HAUNTOPS_DEMO_DIR"])
        if env.get("HAUNTOPS_BENCHMARK_DIR"):
            values["benchmark_dir"] = Path(env["HAUNTOPS_BENCHMARK_DIR"])
        for field, name in (("detection_cycle_seconds", "HAUNTOPS_DETECTION_CYCLE_SECONDS"),
                            ("detection_max_records", "HAUNTOPS_DETECTION_MAX_RECORDS"),
                            ("detection_cycle_budget_seconds", "HAUNTOPS_DETECTION_CYCLE_BUDGET_SECONDS"),
                            ("detection_max_new_incidents", "HAUNTOPS_DETECTION_MAX_NEW_INCIDENTS"),
                            ("log_retention_days", "HAUNTOPS_LOG_RETENTION_DAYS")):
            if env.get(name, "").strip():
                values[field] = env[name].strip()  # validated (and range-checked) by the field definition
        return cls.model_validate(values)
