# Compose smoke test: builds and starts the stack, then waits until every service with a health check is healthy.
# Usage: powershell -ExecutionPolicy Bypass -File scripts/smoke-compose.ps1
$ErrorActionPreference = "Stop"

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    $dockerBin = "C:\Program Files\Docker\Docker\resources\bin"
    if (Test-Path $dockerBin) { $env:Path += ";$dockerBin" } else { Write-Error "docker is not installed or not on PATH."; exit 2 }
}
# Older versions ignore the setting that keeps the test sandbox away from the host (docs/operations.md#sandbox-network).
$engine = docker version --format "{{.Server.Version}}"
if ($LASTEXITCODE -ne 0) { Write-Error "Docker is not running."; exit 2 }
if ($engine -match "^(\d+)\." -and [int]$Matches[1] -lt 28) {
    Write-Error "Docker Engine 28 or later is required, but this is $engine. See docs/operations.md#sandbox-network."; exit 2
}
function New-EncryptionKey {
    $bytes = New-Object byte[] 32
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    [Convert]::ToBase64String($bytes)
}
if (-not (Test-Path ".env")) {
    Copy-Item ".env.example" ".env"
    (Get-Content ".env") `
        -replace "CHANGE_ME_generate_a_long_random_password", ([guid]::NewGuid().ToString("N")) `
        -replace "CHANGE_ME_generate_a_long_random_setup_token", ([guid]::NewGuid().ToString("N") + [guid]::NewGuid().ToString("N")) `
        -replace "CHANGE_ME_generate_with_openssl_rand_base64_32", (New-EncryptionKey) `
        -replace "^HAUNTOPS_PUBLIC_URL=.*", "HAUNTOPS_PUBLIC_URL=http://127.0.0.1:3000" |
        Set-Content ".env"
} elseif (-not (Select-String -Path ".env" -Pattern "^HAUNTOPS_ENCRYPTION_KEY=" -Quiet)) {
    # .env files created before credential encryption existed: add a random key once.
    Add-Content ".env" "HAUNTOPS_ENCRYPTION_KEY=$(New-EncryptionKey)"
    Write-Host "Added a random HAUNTOPS_ENCRYPTION_KEY to .env."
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
