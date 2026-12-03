# Compose smoke test: starts the stack and waits until every service with a health check is healthy.
# Usage: pwsh scripts/smoke-compose.ps1
$ErrorActionPreference = "Stop"

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    Write-Error "docker is not installed or not on PATH."
    exit 2
}
if (-not (Test-Path ".env")) {
    Copy-Item ".env.example" ".env"
    (Get-Content ".env") -replace "CHANGE_ME_generate_a_long_random_password", ([guid]::NewGuid().ToString("N")) | Set-Content ".env"
}

docker compose up -d
$deadline = (Get-Date).AddSeconds(90)
while ((Get-Date) -lt $deadline) {
    $state = docker inspect --format "{{.State.Health.Status}}" (docker compose ps -q postgres)
    if ($state -eq "healthy") { Write-Host "postgres is healthy"; exit 0 }
    Start-Sleep -Seconds 3
}
Write-Error "postgres did not become healthy within 90 seconds."
docker compose logs postgres
exit 1
