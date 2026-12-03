# Recorded model runs

Replay mode (`HAUNTOPS_MODEL_MODE=replay`, the default) answers model calls only from the JSON files in this folder. Each file is a stored real model run. Results that come from these files are labelled **Recorded run** in the UI and stored records.

## Rules

- Recordings are created only by the worker itself, in live mode with recording turned on. Never write or edit a recording by hand. A hand-written file would be invented model output presented as a real run.
- A recording matches a request only when the agent, prompts and output schema are identical (see `request_key` in `hauntops_worker/models/provider.py`). If the prompt or the input changes, record again.
- If no recording matches, the agent reports "No recorded model run matches this input" as a limitation. It never guesses.

## Record runs for the demo

1. In `.env`, set `HAUNTOPS_MODEL_MODE=live`, `HAUNTOPS_RECORD_RUNS=true`, `HAUNTOPS_MODEL_NAME`, `HAUNTOPS_MODEL_API_KEY` and, for non-OpenAI providers, `HAUNTOPS_MODEL_ENDPOINT` (any OpenAI-compatible chat completions endpoint).
2. Reset the demo data so inputs match a fresh install: `docker compose down -v` then `docker compose up -d`.
3. Open the demo incident and click **Investigate**. The worker calls the model and writes a file here (this folder is mounted into the worker container).
4. Set `HAUNTOPS_MODEL_MODE=replay` and `HAUNTOPS_RECORD_RUNS=false`, remove the key, and restart the worker. The same investigation now replays without a key.
5. Review the file (it contains the prompt and the model's response; secrets are redacted before prompts are built) and commit it.

Data egress: in live mode the incident title, description, severity, reported times and project service names are sent to the configured model endpoint, after secret redaction. Replay mode sends nothing.
