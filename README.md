# OpenServerMonitor

Lightweight, open-source, cross-platform server monitoring platform for **Windows** and **Linux** servers (on-premises and AWS EC2), licensed under **Apache 2.0**.

Built with **.NET 11**, **PostgreSQL 18**, **React 19**, **TypeScript**, **Vite**, **Tailwind CSS**, **Apache ECharts**, and **AG Grid Community**.

---

## Features

### Real-Time Telemetry (Strictly Read-Only)
- **CPU:** Total %, user/system/iowait/idle breakdown, per-core utilization bars, and Linux load averages (1/5/15m).
- **Memory & Swap:** Total, used, available, cached, buffers, and swap usage time-series graphs.
- **Processes:** Searchable, sortable table with PID, name, CPU %, Working Set (RSS), Private Memory (Private Bytes), and thread count.
- **Logged-in Sessions:** Active Windows (Interactive/RDP) and Linux (SSH/desktop) sessions.
- **Disks & Live I/O:** Volume usage cards, cross-device **Storage Consumption Overview** stacked bar chart, interactive **Throughput (B/s)** and **IOPS** graphs when selecting a volume, and per-server disk exclusion rules.
- **Network Interfaces:** Per-NIC Rx/Tx throughput charts with distinct colors per interface, active-only filter toggle, IP/MAC/link speed, packets/sec, and error/drop counters.
- **AWS EC2 Discovery:** Automatic IMDSv2 probe (200ms timeout, silent on-prem) tagging `instance-id`, `region`, and `instance-type`.

### Physical Disk Medium Type & S.M.A.R.T. Health
- Polls on agent startup and every **15 minutes** (configurable via `Agent:DiskHealthIntervalMinutes`) without waking idle drives every tick.
- Automatically classifies medium types: **`NVMe SSD`**, **`SATA SSD`**, **`SATA HDD`**, **`SAS SSD`**, **`SAS HDD`**, **`SD Card`**, **`USB SSD/HDD/Drive`**, and **`Virtual Disk`**.
- Reports **Health Status** (`Healthy`, `Warning`, `Critical`, `Unavailable`), **Life Remaining (%)**, **Total Bytes Written (TBW)**, **Total Bytes Read**, **Temperature (°C)**, **Power-On Hours**, **Power Cycles**, **NVMe Available Spare %**, and **Error Counters** (Reallocated / Pending / Media Errors).
- **Windows:** Read-only Storage CIM (`Get-PhysicalDisk`, `Get-StorageReliabilityCounter`, partition drive-letter mapping) + optional `smartctl` enrichment.
- **Linux:** Read-only `lsblk -J` + `smartctl --json=c` (with `nvme smart-log -o json` fallback). Gracefully degrades inside containers/VMs without S.M.A.R.T. access.
- Displays medium badges and quick temperature/life pills on logical volume cards, full health cards on the **Disks** tab, and a **`DiskHealth`** sheet in the Excel report.

### WinDirStat-Style Storage Space Analyzer (On-Demand)
- Strictly read-only, on-demand volume analysis triggered through the Manager → Agent pull channel (zero inbound ports on monitored servers).
- **RBAC:** Triggering/rescanning (`POST /api/v1/servers/{id}/disk-analysis`) is restricted to **`PowerUser` and `Admin`**; `ReadOnly` users can view and export cached results.
- **Interactive ECharts Treemap:** Click any block to zoom in with breadcrumb navigation and full-path hover tooltips.
- **File Types Breakdown:** WinDirStat-style ranked extension list (`.vhdx`, `.iso`, `.log`, `.dll`, etc.) with color swatches, file counts, total bytes, and share bars.
- **Folder Breakdown & Top 50 Largest Files:** Drill-down directory table and searchable largest-files list with copy-path button and **Excel (`.xlsx`) export** (`Summary`, `TopFolders`, `FileTypes`, `LargestFiles`).
- Safely skips reparse points/symlinks and Linux virtual/nested mounts (`/proc`, `/sys`, `/dev`, `/run`, `/snap`), rolls up long folders to top 20 + `"Other (N items)"`, and preserves partial trees if the 120s timeout is reached on massive drives.

### System Logs (Read-Only)
- Streams **Windows Event Log** and **Linux `journald`** entries with persistent SQLite cursor tracking so no duplicates are sent.
- Interactive **AG Grid Community** viewer with severity filter pills, channel/search filtering, uniform status badges, **Wrap Text** toggle, and **Filtered `.xlsx` Export**.

### System Info & Patch Inventory
- Collected on startup and every **6 hours** (strictly read-only): CPU model/cores, OS name/version/build, kernel version, architecture, uptime, and package manager.
- **Installed Applications / Packages** (Windows Registry Uninstall keys, Linux `dpkg-query` / `rpm -qa`).
- **Deployed Windows HotFixes** (`Get-HotFix`) and **Offline Cached Pending Updates** (Windows Update `Online = $false`, `apt list --upgradable`, `dnf check-update --cacheonly`).
- AG Grid sub-tabs with quick search and **`.xlsx` export**.

### Alerting, Real-Time Notifications & Reporting
- Evaluates configurable per-server CPU, Memory, Disk (honoring excluded disks), and Offline heartbeat thresholds.
- **Google Chat Webhook:** 1-minute throttle with deterministic threaded replies.
- **Microsoft Teams Webhook:** 1-minute throttle with Adaptive Cards.
- **Email (SMTP):** 5-minute throttle using encrypted SMTP settings managed in the UI (MailKit).
- **Browser Notifications (SignalR):** Manual opt-in toggle with a **30-minute disconnect watchdog** that warns the user to re-enable if disconnected.
- **Excel (`.xlsx`) Exports:** Full server telemetry workbook (including `DiskHealth`), filtered system logs, system inventory, and WinDirStat disk analysis.

### Management, RBAC & Observability
- **Roles:** `ReadOnly`, `PowerUser`, and `Admin` with JWT auth, invite tokens, change-password flow, and audit logging.
- Dedicated **Server Management**, **User Management**, **Groups Management**, **System Settings** (SMTP + Audit Logs), and **Installers** catalog views.
- Structured **NLog** logging across `Agent`, `Manager`, and `WebApi`.
- Dark Mode (default) and Light Mode toggle.

---

## Architecture

```text
[Monitored Servers]
  └── openservermonitor-agent (SQLite WAL 48h buffer, strictly read-only, Ed25519 signed gzip batches)
         │  HTTPS POST /api/v1/ingest  (also pulls config & on-demand disk scan commands)
         ▼
[openservermonitor-manager] ──(Npgsql binary COPY)──► [PostgreSQL 18 (Daily Partitioned)]
         │  pg_notify (real-time alerts)                          ▲
         ▼                                                        │
[openservermonitor-webapi]  ◄────(SignalR / REST)────► [OpenServerMonitor.Web (Nginx + React 19)]
```

### Key Architectural Choices
- **Agent Local Buffer (ADR-001):** **SQLite in WAL mode** (`Microsoft.EntityFrameworkCore.Sqlite`) for <5 MB overhead, zero daemon processes, persistent log cursors, and automatic 48-hour retention purge.
- **Agent Authentication (ADR-002):** **Ed25519** asymmetric key pairs via pure managed `BouncyCastle.Cryptography`, ±60s replay protection, and zero-downtime dual-key rotation (`PublicKey` + `PendingPublicKey`).
- **High-Throughput Ingestion (ADR-003):** Bounded `Channel<MetricBatchEnvelope>` with parallel writers using Npgsql binary `COPY` into PostgreSQL 18 daily range-partitioned tables.
- **Pull-Based On-Demand Commands (ADR-004):** On-demand tasks (such as WinDirStat storage scans) are queued in PostgreSQL and dispatched inside `IngestResponseDto` on the agent's next outbound push—no inbound ports required.
- **Shared Secret Encryption:** ASP.NET Core Data Protection keys are stored in PostgreSQL so SMTP passwords and webhook URLs encrypted by `WebApi` are decrypted safely by `Manager`.

---

## Local Container Quickstart & Full Test Script

To run all unit tests, build the React UI, start the full Docker Compose stack, and execute live end-to-end smoke tests (auth, group creation, Ed25519 agent registration, installers endpoint, and `.xlsx` export):

**Windows (PowerShell):**
```powershell
.\scripts\test-containers.ps1
# Optional flags: -SkipUnitTests, -TearDown, -AdminPassword <val>
```

**Linux / macOS (Bash):**
```bash
chmod +x scripts/*.sh
./scripts/test-containers.sh
# Optional flags: --skip-unit-tests, --teardown (or set OSM_ADMIN_PASSWORD)
```

Or start containers manually (`postgres` 18, `mailpit`, `manager`, `webapi`, `web`, and a sample `agent`):
```bash
docker compose up --build -d
```

- **Web UI:** http://localhost:8088 (override with `OSM_WEB_PORT`)
- **Agent Manager API:** http://localhost:5100/health
- **Web Query API:** http://localhost:5200/health
- **Mailpit SMTP Web UI:** http://localhost:8025

### Initial Admin Credentials
On first startup, `openservermonitor-webapi` creates `admin@localhost` with a cryptographically random 20-character password and logs it **once** to stdout:
```bash
docker logs osm-webapi
```

To reset the admin password later:
```bash
dotnet openservermonitor-webapi.dll --reset-admin-password
```

---

## Local Development (Debug Mode Scripts & VS Code)

Start the entire local stack in **Debug mode** (automatically stops any conflicting full-stack containers, starts PostgreSQL 18 & Mailpit, builds `OpenServerMonitor.slnx`, starts `Manager`, `WebApi`, registers the local Ed25519 agent, starts `Agent`, and starts the Vite dev server):

**Windows (PowerShell):**
```powershell
.\scripts\start-local.ps1
# Stop all processes (add -StopDocker to also stop PostgreSQL & Mailpit):
.\scripts\stop-local.ps1
```

**Linux / macOS (Bash):**
```bash
chmod +x scripts/*.sh
./scripts/start-local.sh
# Stop all processes (add --stop-docker to also stop PostgreSQL & Mailpit):
./scripts/stop-local.sh
```

- **Web UI (Vite):** http://localhost:5173
- **WebApi:** http://localhost:5200/health
- **Manager:** http://localhost:5100/health
- **Mailpit:** http://localhost:8025
- **Default Dev Admin:** `admin@localhost` / `LocalDevAdmin123!` (override with `-AdminPassword` or `OSM_ADMIN_PASSWORD`; only applied on initial DB seed)
- **Local Logs / Keys / SQLite Buffer:** `.local-run/` (gitignored)

### Debugging in VS Code
Preconfigured [.vscode/launch.json](.vscode/launch.json) and [.vscode/tasks.json](.vscode/tasks.json) are included:
- **Attach to running scripts:** Run `scripts/start-local.*`, then pick **`Attach: .NET Process`** in VS Code to attach to `openservermonitor-manager`, `openservermonitor-webapi`, or `openservermonitor-agent`.
- **Direct F5 debugging:** Run `scripts/stop-local.*`, keep PostgreSQL running, and press **F5** with **`Full Stack: Manager + WebApi + Agent`**.
- **Web UI debugging:** Run task `dev: web-ui` and launch **`Debug: Web UI (Chrome)`** or **`Debug: Web UI (Edge)`**.

```bash
# Manual commands:
docker compose -f docker-compose.dev.yml up -d
dotnet test OpenServerMonitor.slnx -c Release
cd src/OpenServerMonitor.Web && npm ci && npm run build
```

---

## Agent CLI Commands

```bash
# Generate Ed25519 key pair and print the public key for Web UI registration
openservermonitor-agent init

# Print the current public key
openservermonitor-agent show-key

# Generate a new key pair for zero-downtime rotation
openservermonitor-agent rotate-key
```

---

## Packaging & CI/CD

- **GitHub Actions:** [.github/workflows/ci.yml](.github/workflows/ci.yml)
- **GitLab CI:** [.gitlab-ci.yml](.gitlab-ci.yml)
- **Linux (`.deb` / `.rpm` via `nfpm`):** `packaging/nfpm-agent.yaml`, `packaging/nfpm-manager.yaml`, `packaging/nfpm-web.yaml`, `packaging/systemd/`
- **Windows (`.exe` via Inno Setup):** `packaging/windows/agent.iss`, `packaging/windows/manager.iss`, `packaging/windows/web.iss`

Tagging a commit on `main` with **`v*`** (for example, `git tag -a v1.0.1 -m "Release v1.0.1" && git push origin v1.0.1`) triggers GitHub Actions to publish Linux (`linux-x64`, `linux-arm64`) `.deb`/`.rpm` packages, Windows (`win-x64`) `.exe` installers for **agent**, **manager**, and **web**, plus `SHA256SUMS.txt` to GitHub Releases.

---

## License

Apache License 2.0 — see [LICENSE](LICENSE).
