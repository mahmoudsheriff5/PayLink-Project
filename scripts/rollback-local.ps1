param(
    [string]$HealthUrl = "http://localhost:8080/health/ready",
    [int]$MaxAttempts = 20,
    [int]$DelaySeconds = 2
)

$ErrorActionPreference = "Stop"

Write-Host "==> Rolling back PayLink services to :previous image tags..."
$images = @(
    "paylink-project-api",
    "paylink-project-notifications-worker",
    "paylink-project-reconciliation-worker"
)

foreach ($img in $images) {
    $prev = docker images -q "${img}:previous"
    if (-not $prev) {
        Write-Warning "No :previous image found for ${img}; skipping."
        continue
    }
    docker tag "${img}:previous" "${img}:latest"
    Write-Host "Restored ${img}:previous -> ${img}:latest"
}

docker compose up -d --no-build api notifications-worker reconciliation-worker

Write-Host "==> Verifying rolled-back deployment health at $HealthUrl"
for ($i = 1; $i -le $MaxAttempts; $i++) {
    try {
        $response = Invoke-WebRequest -Uri $HealthUrl -UseBasicParsing -TimeoutSec 5
        if ($response.StatusCode -eq 200) {
            Write-Host "Rollback health check PASSED on attempt ${i}: $($response.Content)"
            exit 0
        }
    }
    catch {
        Write-Host "Rollback attempt ${i}/${MaxAttempts}: waiting..."
    }
    Start-Sleep -Seconds $DelaySeconds
}

Write-Error "Rollback health check failed after ${MaxAttempts} attempts."
exit 1
