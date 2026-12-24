<#
.SYNOPSIS
    Bootstraps and starts the full OpenServerMonitor local dev stack in Debug mode.
.DESCRIPTION
    1. Starts PostgreSQL 17 and Mailpit via docker-compose.dev.yml
    2. Builds OpenServerMonitor.slnx once in Debug configuration
    3. Initializes local Ed25519 keys for the collector agent
    4. Starts Manager, WebApi, registers the local agent key, starts Agent, and starts Vite Web UI
#>
param(
    [string]$AdminPassword = $(if ($env:OSM_ADMIN_PASSWORD) { $env:OSM_ADMIN_PASSWORD } else { "LocalDevAdmin123!" }),
    [string]$GroupName = "Local Dev",
    [switch]$SkipBuild,
    [switch]$SkipDocker
)

$ErrorActionPreference = "Stop"

$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$LocalDir = Join-Path $RepoRoot ".local-run"
$AgentDataDir = Join-Path $LocalDir "agent-data"
$LogsDir = Join-Path $LocalDir "logs"
$PidsDir = Join-Path $LocalDir "pids"
$AgentIdFile = Join-Path $LocalDir "agent-id.txt"

New-Item -ItemType Directory -Force -Path $AgentDataDir, $LogsDir, $PidsDir | Out-Null

function Write-Step([string]$msg) {
    Write-Host ""
    Write-Host "==> $msg" -ForegroundColor Cyan
}

function Wait-HttpHealth([string]$Url, [string]$Name, [int]$TimeoutSeconds = 60) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        try {
            $resp = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 3
            if ($resp.StatusCode -eq 200) {
                Write-Host "    $Name is healthy ($Url)" -ForegroundColor Green
                return
            }
        } catch {
            Start-Sleep -Milliseconds 750
        }
    }
    throw "Timed out waiting for $Name at $Url. Check logs in $LogsDir."
}

function Save-Pid([string]$Name, [int]$ProcessId) {
    Set-Content -Path (Join-Path $PidsDir "$Name.pid") -Value $ProcessId -Encoding ascii
}

# 0. Stop any previously running local services so rebuilds never hit locked DLLs
Write-Step "Stopping any previously running local services"
& (Join-Path $PSScriptRoot "stop-local.ps1")

# 1. Start PostgreSQL & Mailpit
if (-not $SkipDocker) {
    Write-Step "Stopping any conflicting full-stack app containers (osm-manager, osm-webapi, osm-web, osm-sample-agent)"
    docker rm -f osm-manager osm-webapi osm-web osm-sample-agent *> $null
    $global:LASTEXITCODE = 0

    Write-Step "Starting PostgreSQL 18 and Mailpit (docker-compose.dev.yml)"
    Push-Location $RepoRoot
    try {
        docker compose -f docker-compose.dev.yml up -d
        if ($LASTEXITCODE -ne 0) { throw "docker compose failed with exit code $LASTEXITCODE" }
    } finally {
        Pop-Location
    }

    Write-Host "    Waiting for PostgreSQL to accept connections..."
    $pgReady = $false
    for ($i = 0; $i -lt 60; $i++) {
        docker exec osm-dev-postgres pg_isready -U osm -d openservermonitor *> $null
        if ($LASTEXITCODE -eq 0) { $pgReady = $true; break }
        Start-Sleep -Seconds 1
    }
    if (-not $pgReady) { throw "PostgreSQL did not become ready within 60 seconds." }
    Write-Host "    PostgreSQL is ready." -ForegroundColor Green
}

# 2. Build .NET solution once in Debug mode
if (-not $SkipBuild) {
    Write-Step "Building OpenServerMonitor.slnx (Debug)"
    Push-Location $RepoRoot
    try {
        dotnet build OpenServerMonitor.slnx -c Debug
        if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }
    } finally {
        Pop-Location
    }
}

# 3. Initialize local Agent Ed25519 keys
Write-Step "Initializing local Agent Ed25519 key pair"
Push-Location $RepoRoot
try {
    dotnet run -c Debug --no-build --project src/OpenServerMonitor.Agent -- init --data-dir "$AgentDataDir" | Out-Null
    $PublicKey = (dotnet run -c Debug --no-build --project src/OpenServerMonitor.Agent -- show-key --data-dir "$AgentDataDir").Trim()
    if ([string]::IsNullOrWhiteSpace($PublicKey)) { throw "Failed to read Agent Ed25519 public key." }
    Write-Host "    Public Key: $PublicKey" -ForegroundColor DarkGray
} finally {
    Pop-Location
}

# 4. Start Manager (Debug)
Write-Step "Starting OpenServerMonitor.Manager (Debug)"
$env:ASPNETCORE_ENVIRONMENT = "Development"
$managerLog = Join-Path $LogsDir "manager.log"
$managerErr = Join-Path $LogsDir "manager.err.log"
$managerProc = Start-Process -FilePath "dotnet" `
    -ArgumentList @("run", "-c", "Debug", "--no-build", "--project", "src/OpenServerMonitor.Manager") `
    -WorkingDirectory $RepoRoot `
    -RedirectStandardOutput $managerLog `
    -RedirectStandardError $managerErr `
    -WindowStyle Hidden `
    -PassThru
Save-Pid "manager" $managerProc.Id
Wait-HttpHealth "http://localhost:5100/health" "Manager"

# 5. Start WebApi (Debug)
Write-Step "Starting OpenServerMonitor.WebApi (Debug)"
$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:OSM_INITIAL_ADMIN_PASSWORD = $AdminPassword
$webApiLog = Join-Path $LogsDir "webapi.log"
$webApiErr = Join-Path $LogsDir "webapi.err.log"
$webApiProc = Start-Process -FilePath "dotnet" `
    -ArgumentList @("run", "-c", "Debug", "--no-build", "--project", "src/OpenServerMonitor.WebApi") `
    -WorkingDirectory $RepoRoot `
    -RedirectStandardOutput $webApiLog `
    -RedirectStandardError $webApiErr `
    -WindowStyle Hidden `
    -PassThru
Save-Pid "webapi" $webApiProc.Id
Wait-HttpHealth "http://localhost:5200/health" "WebApi"

# 6. Bootstrap local Agent registration (idempotent)
Write-Step "Bootstrapping local Agent registration"
$AgentId = ""
if (Test-Path $AgentIdFile) {
    $AgentId = (Get-Content -Path $AgentIdFile -Raw).Trim()
    Write-Host "    Reusing existing local Agent ID: $AgentId" -ForegroundColor Green
} else {
    try {
        $loginBody = @{ email = "admin@localhost"; password = $AdminPassword } | ConvertTo-Json
        $loginResp = Invoke-RestMethod -Method Post -Uri "http://localhost:5200/api/v1/auth/login" -ContentType "application/json" -Body $loginBody
        $headers = @{ Authorization = "Bearer $($loginResp.token)" }

        $groupsResp = Invoke-RestMethod -Method Get -Uri "http://localhost:5200/api/v1/groups" -Headers $headers
        $existingGroup = $groupsResp.groups | Where-Object { $_.name -eq $GroupName } | Select-Object -First 1
        if ($existingGroup) {
            $groupId = $existingGroup.id
        } else {
            $grpBody = @{ name = $GroupName; tag = "dev"; description = "Auto-created local dev group" } | ConvertTo-Json
            $createdGroup = Invoke-RestMethod -Method Post -Uri "http://localhost:5200/api/v1/groups" -Headers $headers -ContentType "application/json" -Body $grpBody
            $groupId = $createdGroup.id
        }

        $hostname = $env:COMPUTERNAME
        if (-not $hostname) { $hostname = [System.Net.Dns]::GetHostName() }
        $serverBody = @{
            hostname = $hostname
            displayName = "Local Dev ($hostname)"
            publicKey = $PublicKey
            groupId = $groupId
            collectionIntervalSeconds = 5
        } | ConvertTo-Json
        $createdServer = Invoke-RestMethod -Method Post -Uri "http://localhost:5200/api/v1/servers" -Headers $headers -ContentType "application/json" -Body $serverBody
        $AgentId = $createdServer.id
        Set-Content -Path $AgentIdFile -Value $AgentId -Encoding ascii
        Write-Host "    Registered local agent: $AgentId (group: $GroupName)" -ForegroundColor Green
    } catch {
        Write-Warning "Could not auto-register local agent (if you changed admin@localhost password, pass -AdminPassword)."
        Write-Warning "Public Key: $PublicKey"
    }
}

# 7. Start Collector Agent (Debug)
Write-Step "Starting OpenServerMonitor.Agent (Debug)"
$env:Agent__ManagerUrl = "http://localhost:5100"
$env:Agent__DataDirectory = $AgentDataDir
$env:Agent__CollectionIntervalSeconds = "5"
$env:Agent__PushIntervalSeconds = "5"
if ($AgentId) { $env:Agent__AgentId = $AgentId }
$agentLog = Join-Path $LogsDir "agent.log"
$agentErr = Join-Path $LogsDir "agent.err.log"
$agentProc = Start-Process -FilePath "dotnet" `
    -ArgumentList @("run", "-c", "Debug", "--no-build", "--project", "src/OpenServerMonitor.Agent") `
    -WorkingDirectory $RepoRoot `
    -RedirectStandardOutput $agentLog `
    -RedirectStandardError $agentErr `
    -WindowStyle Hidden `
    -PassThru
Save-Pid "agent" $agentProc.Id
Write-Host "    Agent started (PID: $($agentProc.Id))" -ForegroundColor Green

# 8. Start React Web UI (Vite Dev Server)
Write-Step "Starting OpenServerMonitor.Web (Vite dev server)"
$WebDir = Join-Path $RepoRoot "src\OpenServerMonitor.Web"
if (-not (Test-Path (Join-Path $WebDir "node_modules"))) {
    Write-Host "    Installing npm packages..."
    Push-Location $WebDir
    try {
        npm.cmd install
        if ($LASTEXITCODE -ne 0) { throw "npm install failed" }
    } finally {
        Pop-Location
    }
}
$webLog = Join-Path $LogsDir "web.log"
$webErr = Join-Path $LogsDir "web.err.log"
$webProc = Start-Process -FilePath "npm.cmd" `
    -ArgumentList @("run", "dev") `
    -WorkingDirectory $WebDir `
    -RedirectStandardOutput $webLog `
    -RedirectStandardError $webErr `
    -WindowStyle Hidden `
    -PassThru
Save-Pid "web" $webProc.Id
Write-Host "    Vite dev server started (PID: $($webProc.Id))" -ForegroundColor Green

Write-Host ""
Write-Host "============================================================" -ForegroundColor Green
Write-Host " OpenServerMonitor Local Stack is RUNNING (Debug Mode)" -ForegroundColor Green
Write-Host "============================================================" -ForegroundColor Green
Write-Host " Web UI   : http://localhost:5173"
Write-Host " WebApi   : http://localhost:5200/health"
Write-Host " Manager  : http://localhost:5100/health"
Write-Host " Mailpit  : http://localhost:8025"
Write-Host " Admin    : admin@localhost  /  $AdminPassword"
if ($AgentId) { Write-Host " Agent ID : $AgentId" }
Write-Host " Logs     : $LogsDir"
Write-Host " Stop     : .\scripts\stop-local.ps1  (add -StopDocker to stop Postgres)"
Write-Host " VS Code  : Use 'Attach: .NET Process' or stop and press F5."
Write-Host "============================================================" -ForegroundColor Green
