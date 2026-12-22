#!/usr/bin/env bash
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PIDS_DIR="$REPO_ROOT/.local-run/pids"
STOP_DOCKER=0

for arg in "$@"; do
  if [[ "$arg" == "--stop-docker" ]]; then
    STOP_DOCKER=1
  fi
done

if [[ -d "$PIDS_DIR" ]]; then
  for pidfile in "$PIDS_DIR"/*.pid; do
    [[ -e "$pidfile" ]] || continue
    name="$(basename "$pidfile" .pid)"
    pid="$(tr -d '\r\n' <"$pidfile")"
    if [[ "$pid" =~ ^[0-9]+$ ]] && kill -0 "$pid" 2>/dev/null; then
      echo "Stopping $name (PID $pid)..."
      kill "$pid" 2>/dev/null || true
    fi
    rm -f "$pidfile"
  done
else
  echo "No PID files found in $PIDS_DIR."
fi

if [[ "$STOP_DOCKER" -eq 1 ]]; then
  echo "Stopping docker-compose.dev.yml services..."
  (cd "$REPO_ROOT" && docker compose -f docker-compose.dev.yml down)
fi

echo "Local OpenServerMonitor stack stopped."
