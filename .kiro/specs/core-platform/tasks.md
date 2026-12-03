# Core platform and UI: tasks

- [x] 2. API skeleton, schema and migrations; `/health`; API container in Compose
- [x] 3. Web shell, local auth, projects and incidents CRUD, demo seed (21 API tests, 2 Playwright tests pass)
- [x] 4. JSON Schema contracts and codegen, job queue, outbox, SignalR, live timeline (30 API tests, 2 Playwright tests; CI workflow written, not yet run on GitHub)
- [x] 7. Accounts: first-run setup with HAUNTOPS_SETUP_TOKEN, admin user management, password change, project members (API 42 tests; setup e2e on a throwaway fresh install)
- [x] 8. Incident lifecycle: resolve with note, reopen, severity and service edits, project services; incident returns to Open when its investigation ends (API 47 tests)
- [x] 9. Operations: admin job queue view and retry of dead-lettered or failed jobs (API 50 tests, worker 40 tests)
