# Toolchain versions

The tools on the development machine (Windows, PowerShell), and the main packages. Last checked on 2026-12-30.

| Tool | Version | Notes |
|---|---|---|
| .NET SDK | 10.0.404 | The API, the contract generator and the sandbox target .NET 10 (LTS, supported until 14 November 2028). They targeted .NET 9 until 2026-12-06; .NET 9 went out of support on 10 November 2026. |
| Node.js | 22.23.1 | npm 10.9.8 |
| Python | 3.14.3 | The worker uses 3.12. |
| PostgreSQL | 17 (container image `postgres:17-alpine`) | |
| Docker Desktop | 4.101.0 (engine 29.10.1) | Installed via winget. In existing Windows shells, add C:\Program Files\Docker\Docker\resources\bin to PATH. |
| Git | 2.41.0 | |

## API packages

EF Core 10.0.16 with Npgsql.EntityFrameworkCore.PostgreSQL 10.0.4 and EFCore.NamingConventions 10.0.1. Microsoft.EntityFrameworkCore.Relational is pinned in Infrastructure so dependent projects resolve the same EF Core version as Npgsql. Tests use Testcontainers.PostgreSql 4.17.0 (requires Docker), Microsoft.AspNetCore.Mvc.Testing and Microsoft.AspNetCore.SignalR.Client 10.0.16 and NJsonSchema 11.6.2 (contract validation). The `dotnet-ef` tool is 10.0.15.

## Web packages

Next.js 16.5.3, React 19.3.1, Tailwind CSS 4.3.5, shadcn/ui (base-nova style) with its chart component on Recharts 3.11.x, @microsoft/signalr 11.0.x, react-day-picker 10.0.3 for the shadcn calendar (it resolves date-fns 4.4.0, also listed directly in `package.json` by the shadcn CLI), @playwright/test (Chromium) for end-to-end tests. Next.js 16 renamed middleware to `proxy.ts`; Cache Components are left off.

## Contract code generation

C#: NJsonSchema.CodeGeneration.CSharp 11.3.2 (`tools/contract-codegen`). Python: datamodel-code-generator 0.28.5 run with `uvx --python 3.12` because it does not support Python 3.14 yet.

## Worker packages

Python 3.12 (`services/ai-worker/.python-version`, image `python:3.12-slim`), managed with uv (`uv.lock`). LangGraph 1.3.6, Pydantic 2.14.4, psycopg 3.3.9, httpx 0.29.0. Code analyzers: tree-sitter 0.27.0, tree-sitter-c-sharp 0.25.1, tree-sitter-typescript 0.23.2, tree-sitter-go 0.25.0, tree-sitter-java 0.23.5 (prebuilt wheels; no compiler needed). The worker image installs git for local repository reads. cryptography 51.0.1 decrypts integration credentials (AES-GCM, same format as the API). Tests: pytest 9.2.0, testcontainers 4.15.0, jsonschema 4.26.0.
