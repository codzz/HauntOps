# Investigation engine: tasks

- [x] 5. Worker with job claiming, triage agent, replay provider (R1, R5)
- [x] 6. Evidence model, structured-log ingestion, log investigator (deterministic, no model call) (R2, R3)
- [x] 12. Code investigator: stack frames to symbols, and the commits before the incident that changed them (R2, R7)
- [x] 13. Restricted test sandbox and test runner stage: the repository's own tests at the suspect commit and its parent (R2)
- [x] 14. Analyst and critic with the investigative score (R4)
- [x] 16. Report stage (R6; see the evidence-reporting spec)
- [x] 20. Proposed actions with approval (R6; see the approval-audit spec)
- [ ] Record real model runs for the demo incidents so replay mode has recordings. Needs the maintainer's model API key (`HAUNTOPS_MODEL_MODE=live`, `HAUNTOPS_RECORD_RUNS=true`).
