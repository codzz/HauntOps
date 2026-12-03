# Investigation engine: design

- Worker: Python with LangGraph and Pydantic. Reads and writes PostgreSQL directly. Never runs migrations.
- Graph: triage -> log investigator -> code investigator -> analyst/critic (max one bounded targeted retrieval) -> report -> proposed action.
- Model provider interface: `replay` (stored real outputs, recording tool) and `live`.
- Log source: structured-log ingestion contract; sample logs in `demo/sample-ecommerce`.
- Analyzers: C# (Tree-sitter or Roslyn) and Python (AST) behind one contract. Fixtures with real git history for each language.
- Score: sum(reliability * 1 for supporting) - sum(reliability * 1 for contradicting), documented in the UI.
- Prompt safety: untrusted-content delimiters, redaction, no shell, no network beyond the model endpoint.
