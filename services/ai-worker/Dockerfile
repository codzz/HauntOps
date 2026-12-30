# The demo data (DEMO DATA) lives outside this folder. docker-compose.yml passes it as the build context "demo", which takes
# the place of this empty stage: docker build --build-context demo=demo services/ai-worker
FROM scratch AS demo

FROM python:3.12-slim
COPY --from=ghcr.io/astral-sh/uv:0.9 /uv /bin/uv

WORKDIR /app
# git reads project repositories (read-only commands only; see hauntops_worker/repos/local_git.py).
RUN apt-get update \
    && apt-get install -y --no-install-recommends git \
    && rm -rf /var/lib/apt/lists/*
ENV UV_COMPILE_BYTECODE=1 UV_LINK_MODE=copy UV_PYTHON_DOWNLOADS=never

# Dependencies first for layer caching, then the worker package.
COPY pyproject.toml uv.lock .python-version ./
RUN uv sync --frozen --no-dev --no-install-project
COPY hauntops_worker ./hauntops_worker
RUN uv sync --frozen --no-dev

RUN useradd --system --uid 10001 --home /app worker \
    && mkdir -p /app/recordings /app/repos \
    && chown -R worker /app/recordings /app/repos
COPY --chown=worker recordings ./recordings
COPY --from=demo / /demo/

ENV PATH="/app/.venv/bin:$PATH" \
    HAUNTOPS_RECORDINGS_DIR=/app/recordings \
    HAUNTOPS_REPOS_ROOT=/app/repos \
    HAUNTOPS_WORKER_HEALTH_FILE=/tmp/hauntops-worker-health
USER worker
CMD ["hauntops-worker"]
