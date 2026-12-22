<#
.SYNOPSIS
    Stops all local OpenServerMonitor dev processes started by scripts/start-local.ps1.
#>
param(
    [switch]$StopDocker
)

$ErrorActionPreference = "Continue"

$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$PidsDir = Join-Path $RepoRoot ".local-run\pids"

if (Test-Path $PidsDir) {
    Get-ChildItem -Path $PidsDir -Filter "*.pid" | ForEach-Object {
        $name = $_.BaseName
        $procId = (Get-Content -Path $_.FullName -Raw).Trim()
        if ($procId -match '^\d+$') {
            $p = Get-Process -Id ([int]$procId) -ErrorAction SilentlyContinue
            if ($p) {
                Write-Host "Stopping $name (PID $procId)..." -ForegroundColor Yellow
                taskkill /PID $procId /T /F *> $null
            }
        }
        Remove-Item -Path $_.FullName -Force -ErrorAction SilentlyContinue
    }
} else {
    Write-Host "No PID files found in $PidsDir." -ForegroundColor DarkGray
}

# Also clean up any lingering local OpenServerMonitor processes not tracked by PID files
foreach ($procName in @("openservermonitor-manager", "openservermonitor-webapi", "openservermonitor-agent")) {
    Get-Process -Name $procName -ErrorAction SilentlyContinue | ForEach-Object {
        Write-Host "Stopping lingering $procName (PID $($_.Id))..." -ForegroundColor Yellow
        Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
    }
}

if ($StopDocker) {
    Write-Host "Stopping docker-compose.dev.yml services..." -ForegroundColor Yellow
    Push-Location $RepoRoot
    try {
        docker compose -f docker-compose.dev.yml down
    } finally {
        Pop-Location
    }
}

Write-Host "Local OpenServerMonitor stack stopped." -ForegroundColor Green
