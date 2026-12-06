# Exports the EF Core migrations as an idempotent SQL script at database/schema.sql.
# The API remains the only owner of the schema: this file is generated from its migrations and is
# used only by worker tests to create a throwaway database. Never edit it by hand.
#   -Check  Regenerate, then fail if the file changed (CI uses this to catch a stale export).
param([switch]$Check)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$out = "database/schema.sql"

function Get-Normalized { if (Test-Path $out) { ([System.IO.File]::ReadAllText((Join-Path $root $out))) -replace "`r`n", "`n" } else { "" } }
$before = Get-Normalized

New-Item -ItemType Directory -Force database | Out-Null
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("schema-" + [guid]::NewGuid().ToString("N") + ".sql")
# The EF Core 10 tool builds without restoring, so restore first (a fresh clone or CI runner has no obj folders).
dotnet restore services/api/HauntOps.Api/HauntOps.Api.csproj --verbosity quiet
if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed." }
dotnet ef migrations script --idempotent --project services/api/HauntOps.Infrastructure --startup-project services/api/HauntOps.Api --output $tmp
if ($LASTEXITCODE -ne 0) { throw "dotnet ef migrations script failed." }
$header = "-- Generated from the API's EF Core migrations by scripts/export-schema.ps1. Do not edit.`n-- Used by worker tests only. The API applies migrations itself at startup.`n"
$body = ([System.IO.File]::ReadAllText($tmp)) -replace "`r`n", "`n"
# Drop the BOM-like leading whitespace differences between platforms.
[System.IO.File]::WriteAllText((Join-Path $root $out), $header + $body.TrimStart([char]0xFEFF))
Remove-Item $tmp

if ($Check) {
    if ($before -ne (Get-Normalized)) {
        Write-Error "database/schema.sql is stale. Run scripts/export-schema.ps1 and commit the result."
        exit 1
    }
    Write-Host "database/schema.sql is up to date."
}
