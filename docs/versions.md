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

## API packages

EF Core 9.0.4 with Npgsql.EntityFrameworkCore.PostgreSQL 9.0.4 and EFCore.NamingConventions 9.0.0. Microsoft.EntityFrameworkCore.Relational is pinned in Infrastructure because Npgsql 9.0.4 would otherwise resolve EF Core 9.0.1 in dependent projects. Tests use Testcontainers.PostgreSql 4.4.0 (requires Docker).
