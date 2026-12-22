# OpenServerMonitor

Lightweight, open-source, cross-platform server monitoring platform for **Windows** and **Linux** servers (on-premises and AWS EC2), licensed under **Apache 2.0**.

## Architecture

OpenServerMonitor uses three decoupled .NET 11 runtime components plus a React 19 SPA:

```text
[Monitored Servers]
  └── openservermonitor-agent (SQLite WAL 48h buffer, read-only, Ed25519 signed gzip batches)
         │  HTTPS POST /api/v1/ingest
         ▼
[openservermonitor-manager] ──(Npgsql binary COPY)──► [PostgreSQL 17+ (Daily Partitioned)]
         │  pg_notify (real-time alerts)                          ▲
         ▼                                                        │
[openservermonitor-webapi]  ◄────(SignalR / REST)────► [OpenServerMonitor.Web (Nginx + React 19)]
```

### Key Architectural Choices
- **Agent Local Buffer (ADR-001):** Uses **SQLite in WAL mode** (`Microsoft.EntityFrameworkCore.Sqlite`) for <5 MB overhead, zero daemon processes, and automatic 48-hour retention purge.
- **Agent Authentication (ADR-002):** **Ed25519** asymmetric key pairs via pure managed `BouncyCastle.Cryptography`, with ±60s timestamp replay protection and zero-downtime dual-key rotation (`PublicKey` + `PendingPublicKey`).
- **High-Throughput Ingestion (ADR-003):** Bounded `Channel<MetricBatchEnvelope>` with parallel writers using Npgsql binary `COPY` into PostgreSQL daily range-partitioned tables.
- **Shared Secret Encryption:** ASP.NET Core Data Protection keys are persisted to PostgreSQL so SMTP passwords and webhook URLs encrypted by `WebApi` are safely decrypted by `Manager`.

## Local Container Quickstart & Full Test Script

To run all unit tests, build the React UI, start the full Docker Compose stack, and execute live end-to-end smoke tests (auth, group creation, Ed25519 agent registration inside the container, installers endpoint, and `.xlsx` export):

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

Or start the containers manually (`postgres`, `mailpit`, `manager`, `webapi`, `web`, and a sample `agent`):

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

## Local Development (Debug Mode Scripts & VS Code)

Start the entire local stack in **Debug mode** (PostgreSQL 17, Mailpit, `Manager`, `WebApi`, auto-bootstrapped `admin@localhost`, local Ed25519 agent key registration, `Agent`, and Vite Web UI with hot reload):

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
- **Default Dev Admin:** `admin@localhost` / `LocalDevAdmin123!` (override with `-AdminPassword` or `OSM_ADMIN_PASSWORD`; only applied on initial DB seed and never overwrites an existing admin password)
- **Local Logs / Keys / SQLite Buffer:** `.local-run/` (gitignored)

### Debugging in VS Code
Preconfigured [.vscode/launch.json](.vscode/launch.json) and [.vscode/tasks.json](.vscode/tasks.json) are included:
- **Attach to running scripts:** Run `scripts/start-local.*`, then in VS Code pick **`Attach: .NET Process`** to debug `openservermonitor-manager`, `openservermonitor-webapi`, or `openservermonitor-agent`.
- **Direct F5 debugging:** Stop running services (`scripts/stop-local.*`), keep PostgreSQL running, and press **F5** with **`Full Stack: Manager + WebApi + Agent`**.
- **Web UI debugging:** Run task `dev: web-ui` and launch **`Debug: Web UI (Chrome)`** or **`Debug: Web UI (Edge)`**.

```bash
# Manual commands:
# 1. Start PostgreSQL & Mailpit
docker compose -f docker-compose.dev.yml up -d

# 2. Run all .NET tests
dotnet test OpenServerMonitor.slnx

# 3. Build the React UI
cd src/OpenServerMonitor.Web
npm ci
npm run build
```

## Agent CLI Commands

```bash
# Generate Ed25519 key pair and print the public key for Web UI registration
openservermonitor-agent init

# Print the current public key
openservermonitor-agent show-key

# Generate a new key pair for zero-downtime rotation
openservermonitor-agent rotate-key
```

## Packaging & CI/CD

- **GitHub Actions:** [.github/workflows/ci.yml](.github/workflows/ci.yml)
- **GitLab CI:** [.gitlab-ci.yml](.gitlab-ci.yml)
- **Linux (`.deb` / `.rpm` via `nfpm`):** `packaging/nfpm-agent.yaml`, `packaging/nfpm-manager.yaml`, `packaging/systemd/`
- **Windows (`.exe` via Inno Setup):** `packaging/windows/agent.iss`, `packaging/windows/manager.iss`

Tagging a commit with `v*` triggers GitHub Actions to publish Linux (`linux-x64`, `linux-arm64`) `.deb`/`.rpm` packages, Windows (`win-x64`) installers, and `SHA256SUMS.txt` to GitHub Releases.

## License

Apache License 2.0 — see [LICENSE](LICENSE).
