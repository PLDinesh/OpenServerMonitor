<#
.SYNOPSIS
    Runs all unit tests, builds the full OpenServerMonitor container stack, and executes live E2E smoke tests.
.PARAMETER AdminPassword
    Initial password for admin@localhost if the container database is fresh (default: ContainerTestAdmin123!).
.PARAMETER SkipUnitTests
    Skip running dotnet test and npm run build before starting containers.
.PARAMETER TearDown
    Run 'docker compose down -v' after tests complete. By default containers remain running for inspection.
#>
param(
    [string]$AdminPassword = $(if ($env:OSM_ADMIN_PASSWORD) { $env:OSM_ADMIN_PASSWORD } else { "ContainerTestAdmin123!" }),
    [switch]$SkipUnitTests,
    [switch]$TearDown
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$WebPort = if ($env:OSM_WEB_PORT) { $env:OSM_WEB_PORT } else { "8088" }
$Passed = 0

function Write-Step([string]$msg) {
    Write-Host ""
    Write-Host "==> $msg" -ForegroundColor Cyan
}

function Assert-Check([bool]$Condition, [string]$Label) {
    if (-not $Condition) {
        throw "FAILED: $Label"
    }
    $script:Passed++
    Write-Host "    [PASS] $Label" -ForegroundColor Green
}

function Wait-Http200([string]$Url, [string]$Name, [int]$TimeoutSeconds = 90) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        try {
            $resp = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 5
            if ($resp.StatusCode -eq 200) {
                Write-Host "    $Name ready ($Url)" -ForegroundColor Green
                return
            }
        } catch {
            Start-Sleep -Seconds 2
        }
    }
    throw "Timed out waiting for $Name at $Url"
}

try {
    # 1. Unit tests & Web UI build
    if (-not $SkipUnitTests) {
        Write-Step "Running .NET unit tests (Release)"
        Push-Location $RepoRoot
        try {
            dotnet test OpenServerMonitor.slnx -c Release
            if ($LASTEXITCODE -ne 0) { throw "dotnet test failed with exit code $LASTEXITCODE" }
        } finally {
            Pop-Location
        }
        Assert-Check $true ".NET unit test suite"

        Write-Step "Building React Web UI"
        $WebDir = Join-Path $RepoRoot "src\OpenServerMonitor.Web"
        Push-Location $WebDir
        try {
            if (-not (Test-Path (Join-Path $WebDir "node_modules"))) {
                npm.cmd install
                if ($LASTEXITCODE -ne 0) { throw "npm install failed" }
            }
            npm.cmd run build
            if ($LASTEXITCODE -ne 0) { throw "npm run build failed" }
        } finally {
            Pop-Location
        }
        Assert-Check $true "React Web UI production build"
    }

    # 2. Build & start full container stack
    Write-Step "Building and starting Docker Compose stack"
    $env:OSM_INITIAL_ADMIN_PASSWORD = $AdminPassword
    Push-Location $RepoRoot
    try {
        docker compose up --build -d
        if ($LASTEXITCODE -ne 0) { throw "docker compose up failed with exit code $LASTEXITCODE" }
    } finally {
        Pop-Location
    }

    Wait-Http200 "http://localhost:5100/health" "Manager"
    Wait-Http200 "http://localhost:5200/health" "WebApi"
    Wait-Http200 "http://localhost:$WebPort/" "Web UI (Nginx)"
    Assert-Check $true "All container health checks passed"

    # Ensure admin@localhost matches $AdminPassword even when reusing an existing PostgreSQL volume
    docker exec osm-webapi dotnet openservermonitor-webapi.dll --reset-admin-password --password $AdminPassword *> $null

    # 3. End-to-end smoke tests via Nginx reverse proxy
    Write-Step "Running live container E2E smoke tests"
    $BaseUrl = "http://localhost:$WebPort"

    $loginBody = @{ email = "admin@localhost"; password = $AdminPassword } | ConvertTo-Json
    $loginResp = Invoke-RestMethod -Method Post -Uri "$BaseUrl/api/v1/auth/login" -ContentType "application/json" -Body $loginBody
    Assert-Check (-not [string]::IsNullOrWhiteSpace($loginResp.token)) "POST /api/v1/auth/login returned JWT"

    $headers = @{ Authorization = "Bearer $($loginResp.token)" }

    $me = Invoke-RestMethod -Method Get -Uri "$BaseUrl/api/v1/auth/me" -Headers $headers
    Assert-Check ($me.role -eq "Admin") "GET /api/v1/auth/me verified Admin role"

    $groupName = "Container Smoke Test"
    $groupsResp = Invoke-RestMethod -Method Get -Uri "$BaseUrl/api/v1/groups" -Headers $headers
    $existingGroup = $groupsResp.groups | Where-Object { $_.name -eq $groupName } | Select-Object -First 1
    if ($existingGroup) {
        $groupId = $existingGroup.id
    } else {
        $grpBody = @{ name = $groupName; tag = "smoke-test"; description = "Created by test-containers.ps1" } | ConvertTo-Json
        $createdGroup = Invoke-RestMethod -Method Post -Uri "$BaseUrl/api/v1/groups" -Headers $headers -ContentType "application/json" -Body $grpBody
        $groupId = $createdGroup.id
    }
    Assert-Check (-not [string]::IsNullOrWhiteSpace($groupId)) "Group '$groupName' exists"

    # Initialize Ed25519 key inside sample agent container
    docker exec osm-sample-agent dotnet openservermonitor-agent.dll init --data-dir /var/lib/openservermonitor-agent | Out-Null
    $pubKey = (docker exec osm-sample-agent dotnet openservermonitor-agent.dll show-key --data-dir /var/lib/openservermonitor-agent).Trim()
    Assert-Check (-not [string]::IsNullOrWhiteSpace($pubKey)) "Sample agent container generated Ed25519 key"

    $srvBody = @{
        hostname = "osm-sample-agent"
        displayName = "Container Sample Agent"
        publicKey = $pubKey
        groupId = $groupId
        collectionIntervalSeconds = 10
    } | ConvertTo-Json
    $createdServer = Invoke-RestMethod -Method Post -Uri "$BaseUrl/api/v1/servers" -Headers $headers -ContentType "application/json" -Body $srvBody
    Assert-Check (-not [string]::IsNullOrWhiteSpace($createdServer.id)) "POST /api/v1/servers registered agent ($($createdServer.id))"

    $groupsAfter = Invoke-RestMethod -Method Get -Uri "$BaseUrl/api/v1/groups" -Headers $headers
    $found = ($groupsAfter.groups | ForEach-Object { $_.servers }) | Where-Object { $_.id -eq $createdServer.id }
    Assert-Check ($null -ne $found) "GET /api/v1/groups contains registered agent"

    $installersResp = Invoke-WebRequest -Method Get -Uri "$BaseUrl/api/v1/installers" -Headers $headers -UseBasicParsing
    Assert-Check ($installersResp.StatusCode -eq 200) "GET /api/v1/installers returned HTTP 200"

    $exportResp = Invoke-WebRequest -Method Get -Uri "$BaseUrl/api/v1/servers/$($createdServer.id)/export?format=xlsx" -Headers $headers -UseBasicParsing
    Assert-Check ($exportResp.StatusCode -eq 200 -and $exportResp.RawContentLength -gt 0) "GET /api/v1/servers/{id}/export returned valid .xlsx ($($exportResp.RawContentLength) bytes)"

    $sysInfoResp = Invoke-WebRequest -Method Get -Uri "$BaseUrl/api/v1/servers/$($createdServer.id)/system-info" -Headers $headers -UseBasicParsing
    Assert-Check ($sysInfoResp.StatusCode -eq 200) "GET /api/v1/servers/{id}/system-info returned HTTP 200"

    Write-Host ""
    Write-Host "============================================================" -ForegroundColor Green
    Write-Host " ALL TESTS PASSED ($Passed checks)" -ForegroundColor Green
    Write-Host "============================================================" -ForegroundColor Green
    Write-Host " Web UI   : http://localhost:$WebPort"
    Write-Host " WebApi   : http://localhost:5200/health"
    Write-Host " Manager  : http://localhost:5100/health"
    Write-Host " Mailpit  : http://localhost:8025"
    Write-Host " Admin    : admin@localhost  /  $AdminPassword"
    if ($TearDown) {
        Write-Host " Note     : Containers will be torn down now (-TearDown)."
    } else {
        Write-Host " TearDown : docker compose down -v"
    }
    Write-Host "============================================================" -ForegroundColor Green
} finally {
    if ($TearDown) {
        Write-Step "Tearing down Docker Compose stack (-TearDown)"
        Push-Location $RepoRoot
        try {
            docker compose down -v
        } finally {
            Pop-Location
        }
    }
}
