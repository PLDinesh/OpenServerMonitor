import { useEffect, useRef, useState } from 'react';
import * as signalR from '@microsoft/signalr';
import { Bell, BellOff, AlertTriangle } from 'lucide-react';
import { getToken } from '../api';
import type { AlertPayload } from '../types';

const WATCHDOG_MS = Number(import.meta.env.VITE_WS_WATCHDOG_MS ?? 1_800_000); // 30 minutes default

interface NotificationToggleProps {
  onAlert: (alert: AlertPayload) => void;
  onDisconnectedBanner: (show: boolean) => void;
}

export function NotificationToggle({ onAlert, onDisconnectedBanner }: NotificationToggleProps) {
  const [enabled, setEnabled] = useState(false);
  const [status, setStatus] = useState<'off' | 'connected' | 'reconnecting' | 'disconnected'>('off');
  const connRef = useRef<signalR.HubConnection | null>(null);
  const lastOkRef = useRef<number>(Date.now());
  const watchdogRef = useRef<number | null>(null);

  useEffect(() => {
    return () => {
      stopConnection();
    };
  }, []);

  async function stopConnection() {
    if (watchdogRef.current) {
      window.clearInterval(watchdogRef.current);
      watchdogRef.current = null;
    }
    if (connRef.current) {
      try { await connRef.current.stop(); } catch { /* ignore */ }
      connRef.current = null;
    }
  }

  async function toggleNotifications() {
    if (enabled) {
      await stopConnection();
      setEnabled(false);
      setStatus('off');
      onDisconnectedBanner(false);
      return;
    }

    if ('Notification' in window && Notification.permission === 'default') {
      try { await Notification.requestPermission(); } catch { /* ignore */ }
    }

    const token = getToken();
    if (!token) return;

    const conn = new signalR.HubConnectionBuilder()
      .withUrl('/hubs/notifications', { accessTokenFactory: () => getToken() ?? '' })
      .withAutomaticReconnect([2000, 5000, 10000, 30000])
      .build();

    conn.on('ReceiveAlert', (payload: AlertPayload) => {
      lastOkRef.current = Date.now();
      onAlert(payload);
      if ('Notification' in window && Notification.permission === 'granted') {
        new Notification(`[OpenServerMonitor] ${payload.title}`, { body: payload.message });
      }
    });

    conn.on('Pong', () => {
      lastOkRef.current = Date.now();
      setStatus('connected');
      onDisconnectedBanner(false);
    });

    conn.onreconnecting(() => setStatus('reconnecting'));
    conn.onreconnected(() => {
      lastOkRef.current = Date.now();
      setStatus('connected');
      onDisconnectedBanner(false);
    });
    conn.onclose(() => {
      setStatus('disconnected');
    });

    try {
      await conn.start();
      connRef.current = conn;
      lastOkRef.current = Date.now();
      setEnabled(true);
      setStatus('connected');
      onDisconnectedBanner(false);

      // 30-minute disconnect watchdog
      watchdogRef.current = window.setInterval(() => {
        if (conn.state === signalR.HubConnectionState.Connected) {
          conn.invoke('Ping').catch(() => {});
        }
        if (Date.now() - lastOkRef.current >= WATCHDOG_MS) {
          setStatus('disconnected');
          setEnabled(false);
          onDisconnectedBanner(true);
          stopConnection();
        }
      }, 30_000);
    } catch {
      setStatus('disconnected');
      setEnabled(false);
      onDisconnectedBanner(true);
    }
  }

  return (
    <button
      onClick={toggleNotifications}
      title="Toggle live browser alert notifications (off by default)"
      className={`inline-flex items-center gap-1.5 rounded-md px-2.5 py-1.5 text-xs font-medium border transition ${
        status === 'connected'
          ? 'bg-emerald-500/10 border-emerald-500/40 text-emerald-400'
          : status === 'reconnecting'
            ? 'bg-amber-500/10 border-amber-500/40 text-amber-400'
            : status === 'disconnected'
              ? 'bg-rose-500/10 border-rose-500/40 text-rose-400'
              : 'bg-slate-800 border-slate-700 text-slate-300 hover:bg-slate-700'
      }`}
    >
      {status === 'connected' && <Bell className="h-3.5 w-3.5" />}
      {status === 'reconnecting' && <AlertTriangle className="h-3.5 w-3.5" />}
      {status === 'disconnected' && <AlertTriangle className="h-3.5 w-3.5" />}
      {status === 'off' && <BellOff className="h-3.5 w-3.5" />}
      <span>
        {status === 'connected' ? 'Alerts Live' : status === 'reconnecting' ? 'Reconnecting' : status === 'disconnected' ? 'Disconnected' : 'Alerts Off'}
      </span>
    </button>
  );
}
