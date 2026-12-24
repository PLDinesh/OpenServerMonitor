# Project Specification & Agent Instructions: OpenServerMonitor

> **Purpose:** Complete engineering blueprint and training reference used to design and build **OpenServerMonitor** from scratch with an AI coding agent.  
> **License:** Apache 2.0 (Open Source)  
> **Primary Stack:** .NET 11 (C#), PostgreSQL 18, SQLite WAL (agent buffer), React 19 (TypeScript, Vite, Tailwind CSS, Apache ECharts, AG Grid Community)  
> **Logging:** NLog (`NLog.Extensions.Logging`) across all .NET services  
> **CI/CD:** GitHub Actions (`.github/workflows/ci.yml`) & GitLab CI (`.gitlab-ci.yml`)

---

## 1. Executive Summary & Core Goals

Build a lightweight, open-source, cross-platform server monitoring platform supporting **Windows** and **Linux** servers hosted both **on-premises** and on **AWS EC2**.

The platform consists of **three decoupled .NET 11 runtime components** plus a **React 19 SPA**:
1. **Data Collector Agent (`openservermonitor-agent`)** — Installed as a `systemd` or Windows Service. **Strictly read-only**, low-priority, buffers metrics locally in SQLite WAL for up to 48 hours, and pushes gzip-compressed Ed25519-signed batches outbound over HTTPS (zero inbound ports).
2. **Agent Manager / Ingestion Service (`openservermonitor-manager`)** — High-throughput ingestion server designed for 200–300 baseline servers (scalable to **10x = 2,000–3,000 servers**). Writes time-series metrics via Npgsql binary `COPY` into daily range-partitioned PostgreSQL 18 tables, dispatches on-demand pull commands, evaluates alert rules, and sends throttled notifications.
3. **Web Query API (`openservermonitor-webapi`)** — Separate backend process dedicated to reads, RBAC/auth/SMTP/audit management, Excel (`.xlsx`) exports, installer catalog downloads, optional bundled `wwwroot/` serving for bare-metal installs, and SignalR real-time alerts.
4. **Web UI (`OpenServerMonitor.Web`)** — `btop`-inspired React 19 dashboard with dark/light mode, server group tree view, telemetry tabs, AG Grid Community views, ECharts visualizations, WinDirStat-style storage analyzer, and manual browser notification controls.

---

## 2. Architectural Decision Records (ADRs)

### ADR-001: Agent Local 48-Hour Buffer — SQLite WAL
- **Decision:** Define `ILocalMetricBuffer` and implement with **SQLite in WAL mode** (`Microsoft.EntityFrameworkCore.Sqlite`) instead of embedded PostgreSQL.
- **Why:** Single-file, zero-daemon, ACID-compliant, <5 MB overhead, and doubles as persistent storage for `log_cursors` (Event Log / `journald` bookmarks).
- **Retention:** Background `BufferRetentionWorker` purges acknowledged batches immediately and deletes any unacknowledged records older than **48 hours**.

### ADR-002: Agent-to-Manager Authentication — Ed25519 Signed Requests
- **Decision:** Pure managed **Ed25519** via `BouncyCastle.Cryptography` (no native libs, no internal CA/PKI).
- **Protocol:** Headers `X-Agent-Id`, `X-Timestamp` (±60s replay window), `X-Signature` (Ed25519 signature over `AgentId + Timestamp + SHA256(Body)`).
- **Zero-Downtime Key Rotation:** Store `PublicKey` and optional `PendingPublicKey` on `Agent`. On the first valid request signed by `PendingPublicKey`, promote it atomically to `PublicKey`.

### ADR-003: High-Throughput Ingestion (10x Scale) — Channel + Binary COPY + Daily Partitions
- **Decision:** Use EF Core for metadata/config/RBAC, and bypass EF Core row-by-row inserts for time-series telemetry.
- **Pipeline:** `POST /api/v1/ingest` validates signature and pushes into a bounded `Channel<MetricBatchEnvelope>` (returning `202 Accepted`). Parallel `MetricIngestionWorker` consumers flush batches via **Npgsql `BeginBinaryImportAsync` (`COPY`)** into PostgreSQL 18 native **daily range-partitioned tables** (`cpu_metrics`, `memory_metrics`, `disk_metrics`, `process_metrics`, `session_metrics`, `network_metrics`, `system_log_entries`).
- **Write-Amplification Protection:** Track `LastSeenUtc` in-memory via `AgentLastSeenTracker` (`ConcurrentDictionary`) and flush periodically.

### ADR-004: Pull-Based On-Demand Commands (WinDirStat Scans)
- **Decision:** Agents never open inbound ports. On-demand operations (such as WinDirStat-style storage space scans) are persisted as `Pending` in PostgreSQL (`agent_disk_analyses`), marked `Running` and returned inside `IngestResponseDto.PendingDiskScans` on the agent's next outbound push, executed on a background worker, and uploaded inside `MetricBatchDto.DiskAnalysisResults`.

### ADR-005: Shared Secret Encryption Across Services
- **Decision:** Persist ASP.NET Core **Data Protection keys** to PostgreSQL (`data_protection_keys` via `IDataProtectionKeyContext`) so SMTP passwords and webhook URLs encrypted by `WebApi` can be decrypted by `Manager`.

---

## 3. Repository Structure

```text
OpenServerMonitor/
├── .github/workflows/ci.yml        # GitHub Actions CI & v* tag release (agent, manager, web)
├── .gitlab-ci.yml                  # GitLab CI parity pipeline
├── .vscode/                        # launch.json, tasks.json, extensions.json
├── .dockerignore                   # Exclude Windows bin/obj/node_modules from Docker builds
├── docker-compose.yml              # Full stack (Postgres 18, Mailpit, Manager, WebApi, Web, Agent)
├── docker-compose.dev.yml          # Local dev dependencies (Postgres 18, Mailpit)
├── scripts/
│   ├── start-local.{ps1,sh}        # Stop stale containers/procs, build Debug, bootstrap & start all
│   ├── stop-local.{ps1,sh}         # Cleanly stop local dev stack
│   └── test-containers.{ps1,sh}    # Unit tests + UI build + live Docker E2E smoke tests
├── packaging/
│   ├── nfpm-{agent,manager,web}.yaml
│   ├── systemd/openservermonitor-{agent,manager,web}.service
│   ├── scripts/{postinstall.sh,preremove.sh}
│   └── windows/{agent,manager,web}.iss
├── src/
│   ├── OpenServerMonitor.Shared/   # DTOs, Enums, Constants, Ed25519KeyHelper
│   ├── OpenServerMonitor.Data/     # EF Core DbContext, Entities, PartitionSqlHelper (idempotent DDL)
│   ├── OpenServerMonitor.Agent/    # Worker Service, collectors, SQLite WAL buffer, NLog
│   ├── OpenServerMonitor.Manager/  # Ingestion API, binary COPY, alerts, notifications, NLog
│   ├── OpenServerMonitor.WebApi/   # Query API, RBAC, SignalR Hub, ClosedXML Excel exports, NLog
│   └── OpenServerMonitor.Web/      # React 19 + TS + Vite + Tailwind + ECharts + AG Grid Community
├── tests/
│   ├── OpenServerMonitor.Shared.Tests/
│   ├── OpenServerMonitor.Agent.Tests/
│   ├── OpenServerMonitor.Manager.Tests/
│   └── OpenServerMonitor.WebApi.Tests/
├── OpenServerMonitor.slnx
├── agent-instructions.md
├── LICENSE
└── README.md
```

---

## 4. Detailed Component Specifications

### 4.1. Data Collector Agent (`OpenServerMonitor.Agent`)
- **Execution Constraints:** Strictly read-only. Windows: `ProcessPriorityClass.BelowNormal`. Linux `systemd`: `Nice=10`, `IOSchedulingClass=idle`, `CPUQuota=10%`, `MemoryMax=150M`.
- **CLI Commands:** `init`, `show-key`, `rotate-key`.
- **Collectors:**
  1. **Core Metrics (default 15s, configurable):** CPU (total, user/sys/iowait/idle, per-core, load avg), Memory & Swap, Disks (usage + real **Read/Write Throughput & IOPS** via `LogicalDisk` perf counters on Windows and `/proc/mounts` + `/proc/diskstats` on Linux; honors `ExcludedDisks`), Processes (RSS + Private Bytes), Sessions (Windows Interactive/RDP, Linux SSH/desktop), Network Interfaces, AWS EC2 IMDSv2 (200ms timeout).
  2. **System Logs (read-only, cursor-tracked):** Windows Event Log and Linux `journald`, persisted cursor in SQLite `log_cursors` table, honors `LogCollectionEnabled`, `MinLogLevel`, and `LogChannels`.
  3. **System Info & Patch Inventory (every 6h, read-only):** CPU model/cores, OS/version/build, kernel version, architecture, uptime, installed packages (Windows Registry Uninstall keys, `dpkg-query`, `rpm -qa`), deployed HotFixes (`Get-HotFix`), and **offline cached pending updates** (`Online = $false`, `apt list --upgradable`, `dnf check-update --cacheonly`).
  4. **Physical Disk Medium Type & S.M.A.R.T. Health (every 15m, read-only):** Classifies `NVMe SSD`, `SATA SSD`, `SATA HDD`, `SAS SSD/HDD`, `SD Card`, `USB SSD/HDD/Drive`, `Virtual Disk`. Collects health status, life remaining %, TBW/TBR, temperature, power-on hours, power cycles, NVMe available spare %, and error counters (reallocated/pending/media). Windows uses Storage CIM (`Get-PhysicalDisk`, `Get-StorageReliabilityCounter`, partition drive-letter map) + optional `smartctl`. Linux uses `lsblk -J` + `smartctl --json=c` + `nvme smart-log -o json` fallback. Gracefully degrades if SMART is unavailable.
  5. **On-Demand WinDirStat Storage Space Analyzer (`DiskSpaceAnalyzer`):** Triggered via `IngestResponseDto.PendingDiskScans`, executed sequentially by `DiskSpaceAnalyzerWorker`. Walks `DirectoryInfo.EnumerateFileSystemInfos` with `IgnoreInaccessible = true` and `AttributesToSkip = FileAttributes.ReparsePoint`. On Linux, skips virtual/nested mounts from `/proc/mounts`. Caps each node to top 20 children + `"Other (N items)"` rollup (depth 1–6, default 4), tracks top 25 extensions and top 50 largest files (min-heap). On timeout (default 120s), sets `TimedOut = true` and **unwinds gracefully without throwing** so `RootNode` is preserved for partial **Treemap** and **Folder Breakdown** rendering.

### 4.2. Agent Manager (`OpenServerMonitor.Manager`)
- `POST /api/v1/ingest`: Validates Ed25519 signature, supports zero-downtime key rotation, enqueues batch into bounded `Channel`, dispatches `Pending` rows from `agent_disk_analyses` (marking them `Running`), and returns `IngestResponseDto` with live agent config.
- `MetricIngestionWorker`: Writes time-series metrics via Npgsql binary `COPY`; upserts `agent_system_inventories`, `agent_disk_health`, and completed `agent_disk_analyses`; evaluates alerts.
- `HeartbeatMonitorWorker`: Marks stale agents `Offline` after `3 * CollectionIntervalSeconds`.
- `PartitionMaintenanceWorker`: Pre-creates future daily partitions and drops expired ones.
- `NotificationDispatcher`:
  - **Google Chat:** 1-minute throttle, deterministic `threadKey` + `REPLY_MESSAGE_FALLBACK_TO_NEW_THREAD`.
  - **Microsoft Teams:** 1-minute throttle, Adaptive Card payload.
  - **Email (SMTP):** 5-minute throttle via **MailKit** (`SendAsync(new MailKit.SendRequest(msg), ct)` on MailKit 5.x).
  - **Browser Alerts:** Publishes via PostgreSQL `pg_notify('openservermonitor_alerts', ...)`.

### 4.3. Web Query API (`OpenServerMonitor.WebApi`)
- **Auth & RBAC:** JWT Bearer tokens, `ReadOnly` (default), `PowerUser`, `Admin`. Seeds `admin@localhost` with a random 20-char password logged once (or `OSM_INITIAL_ADMIN_PASSWORD` in dev). Supports `--reset-admin-password [--password <val>]`.
- **Key Endpoints:**
  - Auth, Invites, Change Password, Groups, Servers (register/update/rotate-key/delete), Users, SMTP config + Test Email, Audit Logs, Installers catalog (path-traversal protected).
  - Metrics: `GET /api/v1/servers/{id}/metrics/{cpu|memory|disks|network|processes|sessions|logs}` + filtered log Excel export.
  - System Info: `GET /api/v1/servers/{id}/system-info` + `/export`.
  - Disk Health: `GET /api/v1/servers/{id}/disk-health` (also included as `DiskHealth` sheet in `/export`).
  - Storage Space Analyzer: `GET /api/v1/servers/{id}/disk-analysis`, `POST /api/v1/servers/{id}/disk-analysis` (**`PowerUser`/`Admin` only** + audit log), `GET /api/v1/servers/{id}/disk-analysis/export`.
  - SignalR Hub: `/hubs/notifications` backed by `PostgresAlertListenerWorker`.
- **Static SPA Serving:** If `wwwroot/index.html` exists (bare-metal installers), serves the bundled React SPA with SPA fallback.

### 4.4. Web UI (`OpenServerMonitor.Web`)
- **Layout:** Left sidebar split into **Monitoring** (collapsible group/server tree with search & live status dots) and **Management** (`ServerManagementView`, `UserManagementView`, `GroupsManagementView`, `InstallersView`, `SystemSettingsView`). Context-aware top bar (time range, Export `.xlsx`, Notification Toggle with 30m disconnect watchdog, dark/light theme, change password, logout).
- **Server Detail Tabs:**
  1. **CPU** (area chart, per-core bars, breakdown, load averages)
  2. **Memory** (RAM/Swap chart and byte cards)
  3. **Processes** (searchable, sortable with Working Set & Private Bytes)
  4. **Sessions** (active Windows/Linux sessions)
  5. **Disks** (cross-device storage consumption stacked bar chart, logical volume cards with medium type badge + temp/life pill + **Analyze** button + Exclude toggle, interactive Read/Write Throughput & IOPS graphs, **StorageAnalyzerPanel** with ECharts Treemap + File Types + Folder Breakdown + Top 50 Largest Files, and **Physical Disks & S.M.A.R.T. Health** cards)
  6. **Network** (distinct per-NIC colors, active-only filter toggle, Rx/Tx chart & table)
  7. **System Logs** (AG Grid Community, uniform badges, Wrap Text toggle, filters, filtered `.xlsx` export)
  8. **System Info** (hardware/OS summary cards, AG Grid tabs for Installed / Pending Updates / Deployed Updates, `.xlsx` export)

---

## 5. CI/CD & Cross-Platform Packaging

Both `.github/workflows/ci.yml` and `.gitlab-ci.yml`:
1. Run `dotnet restore`, `dotnet build -c Release`, `dotnet test -c Release`.
2. Build React UI (`npm ci && npm run build`).
3. Publish self-contained single-file binaries for **`agent`**, **`manager`**, and **`web`** (`linux-x64`, `linux-arm64`, `win-x64`; bundling `wwwroot/` into `web`).
4. Package Linux **`.deb`** and **`.rpm`** via `nfpm` and Windows **`.exe`** via Inno Setup (`iscc`).
5. On GitHub tags matching **`v*`**, filter release assets to **only `.deb`, `.rpm`, `.exe`, and `SHA256SUMS.txt`** (excluding loose `index.html`/`.js`/`.css` files).

---

## 6. Phased Build Roadmap

1. **Phase 1 — Foundation & Data Layer:** Solution (`OpenServerMonitor.slnx`), `Shared` DTOs + Ed25519 helper, `Data` EF Core context + `PartitionSqlHelper`, `docker-compose.dev.yml` (PostgreSQL 18 + Mailpit).
2. **Phase 2 — Collector Agent:** SQLite WAL buffer + 48h purge, OS collectors (metrics, Disk I/O, Event Log/`journald`, 6h System Info, 15m S.M.A.R.T. Health, on-demand WinDirStat `DiskSpaceAnalyzer`), Ed25519 push worker, CLI commands, NLog.
3. **Phase 3 — Manager:** Ed25519 verification + dual-key rotation, bounded `Channel`, Npgsql binary `COPY` writers, pull-command dispatch, heartbeat monitor, partition maintenance, throttled notifications, NLog.
4. **Phase 4 — WebApi:** JWT RBAC, random admin seeding + `--reset-admin-password`, REST endpoints, ClosedXML `.xlsx` exports, SignalR + `pg_notify` listener, NLog.
5. **Phase 5 — Web UI:** React 19 + Tailwind + ECharts + AG Grid Community views (Monitoring, Management, System Logs, System Info, Disks + S.M.A.R.T. + WinDirStat Treemap).
6. **Phase 6 — Dev Experience, Containers & CI/CD:** `start-local`/`stop-local`/`test-containers` scripts, VS Code configs, Dockerfiles, `nfpm` + Inno Setup packaging for Agent/Manager/Web, GitHub Actions & GitLab CI.

---

## 7. Lessons Learned & Training Notes (Common Pitfalls to Avoid)

- **PostgreSQL 18 Docker Volume Layout:** `postgres:18-alpine` requires mounting at `/var/lib/postgresql` (not `/var/lib/postgresql/data`) and a separate named volume (`pgdata18` / `pgdata18_dev`) from PG 17.
- **Cross-OS Docker Builds:** Always include root `.dockerignore` and `src/OpenServerMonitor.Web/.dockerignore` so Windows `obj/`/`bin/`/`node_modules/` are never copied into Linux containers.
- **Stale Container Port Conflicts:** Local dev scripts (`start-local.*`) should remove conflicting full-stack app containers (`osm-manager`, `osm-webapi`, `osm-web`, `osm-sample-agent`) before starting local Debug processes—otherwise an old containerized Manager on `:5100` will silently accept HTTP `202` batches from the local Agent and drop new fields!
- **Partial Timed-Out Disk Scans:** Never abort recursive directory traversal by throwing `OperationCanceledException` when a scan timeout expires; set a flag (`state.TimedOut = true`) and `break` out so parent nodes still compute and return a valid partial `RootNode` tree.
- **`nfpm` Placeholder Expansion:** `nfpm` does not expand `${RID}` inside `contents[].src` paths; preprocess with `sed` into `/tmp/nfpm-*.yaml` before invoking `nfpm pkg`.
- **Windows Release Packaging:** Glob `dist\windows\*.exe` when writing `SHA256SUMS-win-x64.txt` to avoid locking the output file while hashing it.
- **MailKit 5.x API Change:** Use `smtpClient.SendAsync(new MailKit.SendRequest(message), ct)`.
- **NLog Type Ambiguity:** When both `NLog` and `Microsoft.Extensions.Logging` are imported, qualify `Microsoft.Extensions.Logging.ILogger` and configure via `builder.Logging.AddNLog(builder.Configuration)`.
- **ECharts TypeScript Signatures:** ECharts v6 `tooltip.formatter` and `label.formatter` use union callback parameter types (`TopLevelFormatterParams`); type callback arguments cleanly (`raw: unknown` narrowed to the item shape) so `tsc -b` succeeds.
