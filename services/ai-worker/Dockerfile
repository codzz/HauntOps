FROM python:3.12-slim
COPY --from=ghcr.io/astral-sh/uv:0.9 /uv /bin/uv

WORKDIR /app
ENV UV_COMPILE_BYTECODE=1 UV_LINK_MODE=copy UV_PYTHON_DOWNLOADS=never

# Dependencies first for layer caching, then the worker package.
COPY pyproject.toml uv.lock .python-version ./
RUN uv sync --frozen --no-dev --no-install-project
COPY hauntops_worker ./hauntops_worker
RUN uv sync --frozen --no-dev

RUN useradd --system --uid 10001 --home /app worker \
    && mkdir -p /app/recordings \
    && chown -R worker /app/recordings
COPY --chown=worker recordings ./recordings

ENV PATH="/app/.venv/bin:$PATH" \
    HAUNTOPS_RECORDINGS_DIR=/app/recordings \
    HAUNTOPS_WORKER_HEALTH_FILE=/tmp/hauntops-worker-health
USER worker
CMD ["hauntops-worker"]
