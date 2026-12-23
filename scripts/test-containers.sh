#!/usr/bin/env bash
set -euo pipefail

# Runs all unit tests, builds the full OpenServerMonitor container stack, and executes live E2E smoke tests.
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ADMIN_PASSWORD="${OSM_ADMIN_PASSWORD:-ContainerTestAdmin123!}"
WEB_PORT="${OSM_WEB_PORT:-8088}"
SKIP_UNIT_TESTS=0
TEARDOWN=0
PASSED=0

for arg in "$@"; do
  case "$arg" in
    --skip-unit-tests) SKIP_UNIT_TESTS=1 ;;
    --teardown) TEARDOWN=1 ;;
    *) ;;
  esac
done

step() { printf '\n==> %s\n' "$1"; }
pass() { PASSED=$((PASSED + 1)); echo "    [PASS] $1"; }

wait_http200() {
  local url="$1" name="$2" tries=45
  for ((i = 1; i <= tries; i++)); do
    if curl -fsS "$url" >/dev/null 2>&1; then
      echo "    $name ready ($url)"
      return 0
    fi
    sleep 2
  done
  echo "ERROR: Timed out waiting for $name at $url" >&2
  exit 1
}

cleanup() {
  if [[ "$TEARDOWN" -eq 1 ]]; then
    step "Tearing down Docker Compose stack (--teardown)"
    (cd "$REPO_ROOT" && docker compose down -v)
  fi
}
trap cleanup EXIT

# 1. Unit tests & Web UI build
if [[ "$SKIP_UNIT_TESTS" -eq 0 ]]; then
  step "Running .NET unit tests (Release)"
  (cd "$REPO_ROOT" && dotnet test OpenServerMonitor.slnx -c Release)
  pass ".NET unit test suite"

  step "Building React Web UI"
  WEB_DIR="$REPO_ROOT/src/OpenServerMonitor.Web"
  if [[ ! -d "$WEB_DIR/node_modules" ]]; then
    (cd "$WEB_DIR" && npm install)
  fi
  (cd "$WEB_DIR" && npm run build)
  pass "React Web UI production build"
fi

# 2. Build & start full container stack
step "Building and starting Docker Compose stack"
(cd "$REPO_ROOT" && OSM_INITIAL_ADMIN_PASSWORD="$ADMIN_PASSWORD" docker compose up --build -d)

wait_http200 "http://localhost:5100/health" "Manager"
wait_http200 "http://localhost:5200/health" "WebApi"
wait_http200 "http://localhost:$WEB_PORT/" "Web UI (Nginx)"
pass "All container health checks passed"

# Ensure admin@localhost matches $ADMIN_PASSWORD even when reusing an existing PostgreSQL volume
docker exec osm-webapi dotnet openservermonitor-webapi.dll --reset-admin-password --password "$ADMIN_PASSWORD" >/dev/null 2>&1 || true

# 3. End-to-end smoke tests via Nginx reverse proxy
step "Running live container E2E smoke tests"
BASE_URL="http://localhost:$WEB_PORT"

TOKEN="$(curl -fsS -X POST "$BASE_URL/api/v1/auth/login" \
  -H "Content-Type: application/json" \
  -d "{\"email\":\"admin@localhost\",\"password\":\"$ADMIN_PASSWORD\"}" \
  | python3 -c "import sys,json; print(json.load(sys.stdin)['token'])")"
[[ -n "$TOKEN" ]] || { echo "FAILED: login did not return JWT" >&2; exit 1; }
pass "POST /api/v1/auth/login returned JWT"

ROLE="$(curl -fsS -H "Authorization: Bearer $TOKEN" "$BASE_URL/api/v1/auth/me" \
  | python3 -c "import sys,json; print(json.load(sys.stdin)['role'])")"
[[ "$ROLE" == "Admin" ]] || { echo "FAILED: expected Admin role, got $ROLE" >&2; exit 1; }
pass "GET /api/v1/auth/me verified Admin role"

GROUP_NAME="Container Smoke Test"
GROUP_ID="$(curl -fsS -H "Authorization: Bearer $TOKEN" "$BASE_URL/api/v1/groups" \
  | python3 -c "import sys,json; gs=json.load(sys.stdin)['groups']; print(next((g['id'] for g in gs if g['name']=='$GROUP_NAME'),''))")"
if [[ -z "$GROUP_ID" ]]; then
  GROUP_ID="$(curl -fsS -X POST "$BASE_URL/api/v1/groups" \
    -H "Authorization: Bearer $TOKEN" \
    -H "Content-Type: application/json" \
    -d "{\"name\":\"$GROUP_NAME\",\"tag\":\"smoke-test\",\"description\":\"Created by test-containers.sh\"}" \
    | python3 -c "import sys,json; print(json.load(sys.stdin)['id'])")"
fi
[[ -n "$GROUP_ID" ]] || { echo "FAILED: group not created" >&2; exit 1; }
pass "Group '$GROUP_NAME' exists"

docker exec osm-sample-agent dotnet openservermonitor-agent.dll init --data-dir /var/lib/openservermonitor-agent >/dev/null
PUB_KEY="$(docker exec osm-sample-agent dotnet openservermonitor-agent.dll show-key --data-dir /var/lib/openservermonitor-agent | tr -d '\r\n')"
[[ -n "$PUB_KEY" ]] || { echo "FAILED: agent did not produce public key" >&2; exit 1; }
pass "Sample agent container generated Ed25519 key"

SERVER_ID="$(curl -fsS -X POST "$BASE_URL/api/v1/servers" \
  -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" \
  -d "{\"hostname\":\"osm-sample-agent\",\"displayName\":\"Container Sample Agent\",\"publicKey\":\"$PUB_KEY\",\"groupId\":\"$GROUP_ID\",\"collectionIntervalSeconds\":10}" \
  | python3 -c "import sys,json; print(json.load(sys.stdin)['id'])")"
[[ -n "$SERVER_ID" ]] || { echo "FAILED: server registration failed" >&2; exit 1; }
pass "POST /api/v1/servers registered agent ($SERVER_ID)"

FOUND="$(curl -fsS -H "Authorization: Bearer $TOKEN" "$BASE_URL/api/v1/groups" \
  | python3 -c "import sys,json; gs=json.load(sys.stdin)['groups']; print(any(s['id']=='$SERVER_ID' for g in gs for s in g['servers']))")"
[[ "$FOUND" == "True" ]] || { echo "FAILED: registered agent missing from /api/v1/groups" >&2; exit 1; }
pass "GET /api/v1/groups contains registered agent"

curl -fsS -H "Authorization: Bearer $TOKEN" "$BASE_URL/api/v1/installers" >/dev/null
pass "GET /api/v1/installers returned HTTP 200"

TMP_XLSX="$(mktemp)"
curl -fsS -H "Authorization: Bearer $TOKEN" "$BASE_URL/api/v1/servers/$SERVER_ID/export?format=xlsx" -o "$TMP_XLSX"
SIZE="$(wc -c <"$TMP_XLSX")"
rm -f "$TMP_XLSX"
[[ "$SIZE" -gt 0 ]] || { echo "FAILED: empty .xlsx export" >&2; exit 1; }
pass "GET /api/v1/servers/{id}/export returned valid .xlsx ($SIZE bytes)"

curl -fsS -H "Authorization: Bearer $TOKEN" "$BASE_URL/api/v1/servers/$SERVER_ID/system-info" >/dev/null
pass "GET /api/v1/servers/{id}/system-info returned HTTP 200"

cat <<EOF

============================================================
 ALL TESTS PASSED ($PASSED checks)
============================================================
 Web UI   : http://localhost:$WEB_PORT
 WebApi   : http://localhost:5200/health
 Manager  : http://localhost:5100/health
 Mailpit  : http://localhost:8025
 Admin    : admin@localhost  /  $ADMIN_PASSWORD
 TearDown : docker compose down -v
============================================================
EOF
