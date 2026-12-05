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

EF Core 9.0.4 with Npgsql.EntityFrameworkCore.PostgreSQL 9.0.4 and EFCore.NamingConventions 9.0.0. Microsoft.EntityFrameworkCore.Relational is pinned in Infrastructure because Npgsql 9.0.4 would otherwise resolve EF Core 9.0.1 in dependent projects. Tests use Testcontainers.PostgreSql 4.17.0 (requires Docker), Microsoft.AspNetCore.SignalR.Client 9.0.4 and NJsonSchema 11.3.2 (contract validation).

## Web packages

Next.js 16.5.0, React 19.3.1, Tailwind CSS 4.3.3, shadcn/ui (base-nova style) with its chart component on Recharts 3.8.x, @microsoft/signalr 11.0.x, react-day-picker 10.0.2 for the shadcn calendar (it resolves date-fns 4.4.0, also listed directly in `package.json` by the shadcn CLI), @playwright/test (Chromium) for end-to-end tests. Next.js 16 renamed middleware to `proxy.ts`; Cache Components are left off.

## Contract code generation

C#: NJsonSchema.CodeGeneration.CSharp 11.3.2 (`tools/contract-codegen`). Python: datamodel-code-generator 0.28.5 run with `uvx --python 3.12` because it does not support Python 3.14 yet.

## Worker packages

Python 3.12 (`services/ai-worker/.python-version`, image `python:3.12-slim`), managed with uv (`uv.lock`). LangGraph 1.2.25, Pydantic 2.14.4, psycopg 3.3.9, httpx 0.29.0. Code analyzers: tree-sitter 0.27.0, tree-sitter-c-sharp 0.24.0, tree-sitter-typescript 0.23.2 (prebuilt wheels; no compiler needed). The worker image installs git for local repository reads. cryptography 51.0.1 decrypts integration credentials (AES-GCM, same format as the API). Tests: pytest 9.2.0, testcontainers 4.15.0, jsonschema 4.26.0.
