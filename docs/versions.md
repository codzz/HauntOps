# Toolchain versions

Recorded during Task 1 on the development machine (Windows, PowerShell).

| Tool | Version | Notes |
|---|---|---|
| .NET SDK | 9.0.302 | The specification names .NET 10. Only 9.0 is installed here, so the API targets `net9.0`. Revisit when .NET 10 is available. |
| Node.js | 22.23.1 | npm 10.9.8 |
| Python | 3.14.3 | Check LangGraph/Pydantic wheel support in Task 5. Pin to 3.12 in the worker Dockerfile if needed. |
| PostgreSQL | 17 (container image `postgres:17-alpine`) | |
| Docker Desktop | 4.101.0 (engine 29.10.1) | Installed via winget. In existing Windows shells, add C:\Program Files\Docker\Docker\resources\bin to PATH. |
| Git | 2.41.0 | |
