# Runs the browser tests that need a fresh installation (first-run setup) against a throwaway stack.
# The stack uses its own Compose project name, ports and database volume, so your normal installation
# and its data are never touched. The throwaway stack and its volume are removed at the end.
# Usage: powershell -ExecutionPolicy Bypass -File scripts/e2e-fresh-install.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    $dockerBin = "C:\Program Files\Docker\Docker\resources\bin"
    if (Test-Path $dockerBin) { $env:Path += ";$dockerBin" } else { throw "docker is not installed or not on PATH." }
}

$project = "hauntops-fresh"   # never your normal project name
$envFile = Join-Path ([System.IO.Path]::GetTempPath()) "hauntops-fresh.env"
$keyBytes = New-Object byte[] 32
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($keyBytes)
(Get-Content ".env.example") `
    -replace "CHANGE_ME_generate_a_long_random_password", ([guid]::NewGuid().ToString("N")) `
    -replace "CHANGE_ME_generate_a_long_random_setup_token", ([guid]::NewGuid().ToString("N") + [guid]::NewGuid().ToString("N")) `
    -replace "CHANGE_ME_generate_with_openssl_rand_base64_32", [Convert]::ToBase64String($keyBytes) `
    -replace "^POSTGRES_PORT=.*", "POSTGRES_PORT=15432" `
    -replace "^API_PORT=.*", "API_PORT=18080" `
    -replace "^WEB_PORT=.*", "WEB_PORT=13000" `
    -replace "^HAUNTOPS_PUBLIC_URL=.*", "HAUNTOPS_PUBLIC_URL=http://127.0.0.1:13000" `
    -replace "^HAUNTOPS_AUTH_RATE_LIMIT_PER_MINUTE=.*", "HAUNTOPS_AUTH_RATE_LIMIT_PER_MINUTE=200" |
    Set-Content $envFile

$compose = @("compose", "-p", $project, "--env-file", $envFile)
$exit = 1
try {
    & docker @compose up -d --build --wait --wait-timeout 300
    if ($LASTEXITCODE -ne 0) { throw "The throwaway stack did not become healthy." }
    Push-Location apps/web
    $env:E2E_FRESH_INSTALL = "1"
    $env:E2E_ENV_FILE = $envFile
    $env:E2E_BASE_URL = "http://127.0.0.1:13000"
    $env:E2E_API_URL = "http://127.0.0.1:18080"
    npx playwright test
    $exit = $LASTEXITCODE
    Pop-Location
} finally {
    & docker @compose down -v --remove-orphans
    Remove-Item $envFile -ErrorAction SilentlyContinue
    Remove-Item Env:E2E_FRESH_INSTALL, Env:E2E_ENV_FILE, Env:E2E_BASE_URL, Env:E2E_API_URL -ErrorAction SilentlyContinue
}
exit $exit
