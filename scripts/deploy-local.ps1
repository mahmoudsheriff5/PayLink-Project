param(
    [string]$HealthUrl = "http://localhost:8080/health/ready",
    [int]$MaxAttempts = 30,
    [int]$DelaySeconds = 2
)

$ErrorActionPreference = "Stop"

Write-Host "==> Tagging current images as :previous for rollback safety..."
$images = @(
    "paylink-project-api",
    "paylink-project-notifications-worker",
    "paylink-project-reconciliation-worker"
)

foreach ($img in $images) {
    $exists = docker images -q "${img}:latest"
    if ($exists) {
        docker tag "${img}:latest" "${img}:previous"
        Write-Host "Tagged ${img}:latest -> ${img}:previous"
    }
}

Write-Host "==> Building and starting full PayLink stack via Docker Compose..."
docker compose up -d --build

Write-Host "==> Polling readiness endpoint: $HealthUrl"
$healthy = $false
for ($i = 1; $i -le $MaxAttempts; $i++) {
    try {
        $response = Invoke-WebRequest -Uri $HealthUrl -UseBasicParsing -TimeoutSec 5
        if ($response.StatusCode -eq 200) {
            Write-Host "Health check PASSED on attempt ${i}: $($response.Content)"
            $healthy = $true
            break
        }
    }
    catch {
        Write-Host "Attempt ${i}/${MaxAttempts}: waiting for API readiness..."
    }
    Start-Sleep -Seconds $DelaySeconds
}

if (-not $healthy) {
    Write-Error "Health check FAILED after ${MaxAttempts} attempts. Triggering rollback..."
    & "$PSScriptRoot/rollback-local.ps1" -HealthUrl $HealthUrl
    exit 1
}

Write-Host "==> Local deployment succeeded and passed /health/ready."
