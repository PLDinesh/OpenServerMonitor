#!/bin/sh
set -e
if command -v systemctl >/dev/null 2>&1; then
    systemctl stop openservermonitor-agent.service >/dev/null 2>&1 || true
    systemctl disable openservermonitor-agent.service >/dev/null 2>&1 || true
fi
