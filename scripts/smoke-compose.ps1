# Compose smoke test: builds and starts the stack, then waits until every service with a health check is healthy.
# Usage: powershell -ExecutionPolicy Bypass -File scripts/smoke-compose.ps1
$ErrorActionPreference = "Stop"

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    $dockerBin = "C:\Program Files\Docker\Docker\resources\bin"
    if (Test-Path $dockerBin) { $env:Path += ";$dockerBin" } else { Write-Error "docker is not installed or not on PATH."; exit 2 }
}
if (-not (Test-Path ".env")) {
    Copy-Item ".env.example" ".env"
    (Get-Content ".env") `
        -replace "CHANGE_ME_generate_a_long_random_password", ([guid]::NewGuid().ToString("N")) `
        -replace "CHANGE_ME_generate_a_long_random_setup_token", ([guid]::NewGuid().ToString("N") + [guid]::NewGuid().ToString("N")) |
        Set-Content ".env"
}

# Docker writes build progress to stderr. Windows PowerShell 5.1 turns redirected stderr into errors, so judge
# the build by its exit code instead.
$ErrorActionPreference = "Continue"
docker compose up -d --build
if ($LASTEXITCODE -ne 0) { Write-Error "docker compose up failed (exit $LASTEXITCODE)."; exit 1 }
$ErrorActionPreference = "Stop"
$services = docker compose config --services
$deadline = (Get-Date).AddSeconds(180)
$pending = @($services)
while ($pending.Count -gt 0 -and (Get-Date) -lt $deadline) {
    $pending = @($pending | Where-Object {
        $id = docker compose ps -q $_
        $state = if ($id) { docker inspect --format "{{.State.Health.Status}}" $id } else { "missing" }
        if ($state -eq "healthy") { Write-Host "$_ is healthy"; $false } else { $true }
    })
    if ($pending.Count -gt 0) { Start-Sleep -Seconds 3 }
}
if ($pending.Count -gt 0) {
    Write-Error ("Not healthy within 180 seconds: " + ($pending -join ", "))
    docker compose logs --tail 50
    exit 1
}
exit 0
