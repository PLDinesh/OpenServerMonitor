#!/bin/sh
set -e
if ! id -u openservermonitor >/dev/null 2>&1; then
    useradd --system --no-create-home --shell /usr/sbin/nologin openservermonitor
fi
mkdir -p /var/lib/openservermonitor-agent /var/lib/openservermonitor-manager /var/lib/openservermonitor-web /etc/openservermonitor
chown -R openservermonitor:openservermonitor /var/lib/openservermonitor-agent /var/lib/openservermonitor-manager /var/lib/openservermonitor-web
if command -v systemctl >/dev/null 2>&1; then
    systemctl daemon-reload || true
fi
