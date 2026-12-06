# Runs the black-box security probe (scripts/security-probe.py) against a throwaway stack in the standard profile.
# The stack uses its own Compose project name, ports and database volume, so your installation and its data are
# never touched. It is removed at the end. Needs Docker and uv.
# Usage: powershell -ExecutionPolicy Bypass -File scripts/security-probe.ps1 [-Keep]
#   -Keep  leave the stack running afterwards (http://127.0.0.1:23000, API on 28080) to look around.
param([switch]$Keep)
$ErrorActionPreference = "Continue"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    $dockerBin = "C:\Program Files\Docker\Docker\resources\bin"
    if (Test-Path $dockerBin) { $env:Path += ";$dockerBin" } else { throw "docker is not installed or not on PATH." }
}

$project = "hauntops-probe"   # never your normal project name
$envFile = Join-Path ([System.IO.Path]::GetTempPath()) "hauntops-probe.env"
$keyBytes = New-Object byte[] 32
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($keyBytes)
$setupToken = [guid]::NewGuid().ToString("N") + [guid]::NewGuid().ToString("N")
(Get-Content ".env.example") `
    -replace "CHANGE_ME_generate_a_long_random_password", ([guid]::NewGuid().ToString("N")) `
    -replace "CHANGE_ME_generate_a_long_random_setup_token", $setupToken `
    -replace "CHANGE_ME_generate_with_openssl_rand_base64_32", [Convert]::ToBase64String($keyBytes) `
    -replace "^HAUNTOPS_PROFILE=.*", "HAUNTOPS_PROFILE=standard" `
    -replace "^POSTGRES_PORT=.*", "POSTGRES_PORT=25432" `
    -replace "^API_PORT=.*", "API_PORT=28080" `
    -replace "^WEB_PORT=.*", "WEB_PORT=23000" `
    -replace "^HAUNTOPS_AUTH_RATE_LIMIT_PER_MINUTE=.*", "HAUNTOPS_AUTH_RATE_LIMIT_PER_MINUTE=200" |
    Set-Content $envFile

$compose = @("compose", "-p", $project, "--env-file", $envFile)
$exit = 1
try {
    & docker @compose up -d --build --wait --wait-timeout 300
    if ($LASTEXITCODE -ne 0) { throw "The throwaway stack did not become healthy." }
    $out = Join-Path ([System.IO.Path]::GetTempPath()) "hauntops-probe-results.json"
    uv run --no-project -q --with httpx python scripts/security-probe.py http://127.0.0.1:28080 http://127.0.0.1:23000 $setupToken $out
    $exit = $LASTEXITCODE
    Write-Host "Results: $out"
} finally {
    if (-not $Keep) {
        & docker @compose down -v --remove-orphans
        Remove-Item $envFile -ErrorAction SilentlyContinue
    }
}
exit $exit
