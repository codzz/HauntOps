# Investigation engine: design

- Worker: Python with LangGraph and Pydantic. Reads and writes PostgreSQL directly. Never runs migrations.
- Graph: triage -> log investigator -> code investigator -> test runner -> analyst/critic -> report. Proposed actions are created by people from the incident page and go through approval (see the approval-audit spec).
- Only triage calls a model. The other stages are deterministic and work from stored records, so an investigation is useful without a model key.
- Model provider interface: `replay` (stored real outputs, labelled "recorded run") and `live` (OpenAI-compatible endpoint, optional recording).
- Log source: structured-log and OTLP ingestion; demo logs in `demo/*/logs` (DEMO DATA).
- Code investigator: stack frames from log evidence are mapped to symbols with the language analyzers, then commits from the 7 days before the incident (at most 20) that changed or introduced those files are listed. Every finding says it is a correlation, not proof of cause.
- Test runner: the sandbox service runs the repository's own tests (`dotnet-test` or `pytest`, from an allow list) at the suspect commit and its parent, on an internal network with no internet, read-only, with all capabilities dropped. See `docs/sandbox.md`.
- Score: sum of supporting evidence reliability minus sum of contradicting evidence reliability, called the investigative score and never a probability. See `docs/hypotheses.md`.
- Prompt safety: untrusted-content delimiters, redaction, no shell, no network beyond the model endpoint.

## Tests
- Worker: `test_jobs.py`, `test_processor.py`, `test_log_investigator.py`, `test_code_investigator.py`, `test_test_runner.py`, `test_analyst_critic.py`, `test_report.py`, `test_safety_and_provider.py`.
- Sandbox: `services/sandbox/tests/test_sandbox.py`.
- API: `InvestigationTests.cs`, `TestRunTests.cs`, `HypothesisTests.cs`.
- E2E: a C# and a Python demo investigation from incident to report.
