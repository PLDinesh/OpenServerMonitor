#!/usr/bin/env bash
set -euo pipefail

# Bootstraps and starts the full OpenServerMonitor local dev stack in Debug mode.
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
LOCAL_DIR="$REPO_ROOT/.local-run"
AGENT_DATA_DIR="$LOCAL_DIR/agent-data"
LOGS_DIR="$LOCAL_DIR/logs"
PIDS_DIR="$LOCAL_DIR/pids"
AGENT_ID_FILE="$LOCAL_DIR/agent-id.txt"

ADMIN_PASSWORD="${OSM_ADMIN_PASSWORD:-LocalDevAdmin123!}"
GROUP_NAME="${OSM_LOCAL_GROUP:-Local Dev}"
SKIP_BUILD=0
SKIP_DOCKER=0

for arg in "$@"; do
  case "$arg" in
    --skip-build) SKIP_BUILD=1 ;;
    --skip-docker) SKIP_DOCKER=1 ;;
    *) ;;
  esac
done

mkdir -p "$AGENT_DATA_DIR" "$LOGS_DIR" "$PIDS_DIR"

step() { printf '\n==> %s\n' "$1"; }

wait_http() {
  local url="$1" name="$2" tries=80
  for ((i = 1; i <= tries; i++)); do
    if curl -fsS "$url" >/dev/null 2>&1; then
      echo "    $name is healthy ($url)"
      return 0
    fi
    sleep 0.75
  done
  echo "ERROR: Timed out waiting for $name at $url. Check logs in $LOGS_DIR." >&2
  exit 1
}

# 0. Stop any previously running local services so rebuilds never hit locked files
step "Stopping any previously running local services"
bash "$REPO_ROOT/scripts/stop-local.sh"

# 1. Start PostgreSQL & Mailpit
if [[ "$SKIP_DOCKER" -eq 0 ]]; then
  step "Stopping any conflicting full-stack app containers (osm-manager, osm-webapi, osm-web, osm-sample-agent)"
  docker rm -f osm-manager osm-webapi osm-web osm-sample-agent >/dev/null 2>&1 || true

  step "Starting PostgreSQL 18 and Mailpit (docker-compose.dev.yml)"
  (cd "$REPO_ROOT" && docker compose -f docker-compose.dev.yml up -d)
  echo "    Waiting for PostgreSQL to accept connections..."
  for ((i = 1; i <= 60; i++)); do
    if docker exec osm-dev-postgres pg_isready -U osm -d openservermonitor >/dev/null 2>&1; then
      echo "    PostgreSQL is ready."
      break
    fi
    if [[ "$i" -eq 60 ]]; then
      echo "ERROR: PostgreSQL did not become ready within 60s." >&2
      exit 1
    fi
    sleep 1
  done
fi

# 2. Build .NET solution once in Debug mode
if [[ "$SKIP_BUILD" -eq 0 ]]; then
  step "Building OpenServerMonitor.slnx (Debug)"
  (cd "$REPO_ROOT" && dotnet build OpenServerMonitor.slnx -c Debug)
fi

# 3. Initialize local Agent Ed25519 keys
step "Initializing local Agent Ed25519 key pair"
(cd "$REPO_ROOT" && dotnet run -c Debug --no-build --project src/OpenServerMonitor.Agent -- init --data-dir "$AGENT_DATA_DIR" >/dev/null)
PUBLIC_KEY="$(cd "$REPO_ROOT" && dotnet run -c Debug --no-build --project src/OpenServerMonitor.Agent -- show-key --data-dir "$AGENT_DATA_DIR" | tr -d '\r\n')"
echo "    Public Key: $PUBLIC_KEY"

# 4. Start Manager (Debug)
step "Starting OpenServerMonitor.Manager (Debug)"
(
  cd "$REPO_ROOT"
  ASPNETCORE_ENVIRONMENT=Development \
    nohup dotnet run -c Debug --no-build --project src/OpenServerMonitor.Manager \
    >"$LOGS_DIR/manager.log" 2>"$LOGS_DIR/manager.err.log" &
  echo $! >"$PIDS_DIR/manager.pid"
)
wait_http "http://localhost:5100/health" "Manager"

# 5. Start WebApi (Debug)
step "Starting OpenServerMonitor.WebApi (Debug)"
(
  cd "$REPO_ROOT"
  ASPNETCORE_ENVIRONMENT=Development \
  OSM_INITIAL_ADMIN_PASSWORD="$ADMIN_PASSWORD" \
    nohup dotnet run -c Debug --no-build --project src/OpenServerMonitor.WebApi \
    >"$LOGS_DIR/webapi.log" 2>"$LOGS_DIR/webapi.err.log" &
  echo $! >"$PIDS_DIR/webapi.pid"
)
wait_http "http://localhost:5200/health" "WebApi"

# 6. Bootstrap local Agent registration (idempotent)
step "Bootstrapping local Agent registration"
AGENT_ID=""
if [[ -f "$AGENT_ID_FILE" ]]; then
  AGENT_ID="$(tr -d '\r\n' <"$AGENT_ID_FILE")"
  echo "    Reusing existing local Agent ID: $AGENT_ID"
else
  HOST_NAME="$(hostname)"
  TOKEN="$(curl -fsS -X POST "http://localhost:5200/api/v1/auth/login" \
    -H "Content-Type: application/json" \
    -d "{\"email\":\"admin@localhost\",\"password\":\"$ADMIN_PASSWORD\"}" \
    | python3 -c "import sys,json; print(json.load(sys.stdin)['token'])" 2>/dev/null || true)"

  if [[ -n "$TOKEN" ]]; then
    GROUP_ID="$(curl -fsS -H "Authorization: Bearer $TOKEN" "http://localhost:5200/api/v1/groups" \
      | python3 -c "import sys,json; gs=json.load(sys.stdin)['groups']; print(next((g['id'] for g in gs if g['name']=='$GROUP_NAME'),''))")"
    if [[ -z "$GROUP_ID" ]]; then
      GROUP_ID="$(curl -fsS -X POST "http://localhost:5200/api/v1/groups" \
        -H "Authorization: Bearer $TOKEN" \
        -H "Content-Type: application/json" \
        -d "{\"name\":\"$GROUP_NAME\",\"tag\":\"dev\",\"description\":\"Auto-created local dev group\"}" \
        | python3 -c "import sys,json; print(json.load(sys.stdin)['id'])")"
    fi

    AGENT_ID="$(curl -fsS -X POST "http://localhost:5200/api/v1/servers" \
      -H "Authorization: Bearer $TOKEN" \
      -H "Content-Type: application/json" \
      -d "{\"hostname\":\"$HOST_NAME\",\"displayName\":\"Local Dev ($HOST_NAME)\",\"publicKey\":\"$PUBLIC_KEY\",\"groupId\":\"$GROUP_ID\",\"collectionIntervalSeconds\":5}" \
      | python3 -c "import sys,json; print(json.load(sys.stdin)['id'])")"
    echo "$AGENT_ID" >"$AGENT_ID_FILE"
    echo "    Registered local agent: $AGENT_ID (group: $GROUP_NAME)"
  else
    echo "WARNING: Could not auto-register local agent (if you changed admin@localhost password, set OSM_ADMIN_PASSWORD)." >&2
    echo "Public Key: $PUBLIC_KEY" >&2
  fi
fi

# 7. Start Collector Agent (Debug)
step "Starting OpenServerMonitor.Agent (Debug)"
(
  cd "$REPO_ROOT"
  Agent__ManagerUrl="http://localhost:5100" \
  Agent__DataDirectory="$AGENT_DATA_DIR" \
  Agent__AgentId="$AGENT_ID" \
  Agent__CollectionIntervalSeconds="5" \
  Agent__PushIntervalSeconds="5" \
    nohup dotnet run -c Debug --no-build --project src/OpenServerMonitor.Agent \
    >"$LOGS_DIR/agent.log" 2>"$LOGS_DIR/agent.err.log" &
  echo $! >"$PIDS_DIR/agent.pid"
)
echo "    Agent started (PID: $(cat "$PIDS_DIR/agent.pid"))"

# 8. Start React Web UI (Vite dev server)
step "Starting OpenServerMonitor.Web (Vite dev server)"
WEB_DIR="$REPO_ROOT/src/OpenServerMonitor.Web"
if [[ ! -d "$WEB_DIR/node_modules" ]]; then
  echo "    Installing npm packages..."
  (cd "$WEB_DIR" && npm install)
fi
(
  cd "$WEB_DIR"
  nohup npm run dev >"$LOGS_DIR/web.log" 2>"$LOGS_DIR/web.err.log" &
  echo $! >"$PIDS_DIR/web.pid"
)
echo "    Vite dev server started (PID: $(cat "$PIDS_DIR/web.pid"))"

cat <<EOF

============================================================
 OpenServerMonitor Local Stack is RUNNING (Debug Mode)
============================================================
 Web UI   : http://localhost:5173
 WebApi   : http://localhost:5200/health
 Manager  : http://localhost:5100/health
 Mailpit  : http://localhost:8025
 Admin    : admin@localhost  /  $ADMIN_PASSWORD
 Agent ID : ${AGENT_ID:-<unregistered>}
 Logs     : $LOGS_DIR
 Stop     : ./scripts/stop-local.sh  (add --stop-docker to stop Postgres)
 VS Code  : Use 'Attach: .NET Process' or stop and press F5.
============================================================
EOF
