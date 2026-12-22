import { useEffect, useMemo, useState } from 'react';
import { History, Mail, Search, Send, X } from 'lucide-react';
import { apiFetch } from '../api';
import type { AuditLogEntry } from '../types';

export function SystemSettingsView() {
  const [tab, setTab] = useState<'smtp' | 'audit'>('smtp');
  const [banner, setBanner] = useState<{ kind: 'ok' | 'err'; text: string } | null>(null);

  // SMTP fields
  const [host, setHost] = useState('');
  const [port, setPort] = useState(587);
  const [useTls, setUseTls] = useState(true);
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [hasPassword, setHasPassword] = useState(false);
  const [fromAddress, setFromAddress] = useState('alerts@example.com');
  const [fromName, setFromName] = useState('OpenServerMonitor');
  const [saving, setSaving] = useState(false);

  const [testTo, setTestTo] = useState('');
  const [testing, setTesting] = useState(false);

  // Audit logs
  const [logs, setLogs] = useState<AuditLogEntry[]>([]);
  const [logQuery, setLogQuery] = useState('');

  useEffect(() => {
    apiFetch<{
      configured?: boolean;
      host?: string;
      port?: number;
      useTls?: boolean;
      username?: string;
      hasPassword?: boolean;
      fromAddress?: string;
      fromName?: string;
    }>('/api/v1/admin/smtp')
      .then((r) => {
        if (r.host) setHost(r.host);
        if (r.port) setPort(r.port);
        if (r.useTls !== undefined) setUseTls(r.useTls);
        if (r.username) setUsername(r.username);
        if (r.hasPassword !== undefined) setHasPassword(r.hasPassword);
        if (r.fromAddress) setFromAddress(r.fromAddress);
        if (r.fromName) setFromName(r.fromName);
      })
      .catch(() => {});
  }, []);

  useEffect(() => {
    if (tab === 'audit') {
      apiFetch<AuditLogEntry[]>('/api/v1/admin/audit-logs')
        .then(setLogs)
        .catch(() => {});
    }
  }, [tab]);

  const filteredLogs = useMemo(() => {
    const q = logQuery.trim().toLowerCase();
    if (!q) return logs;
    return logs.filter(
      (l) =>
        l.userEmail.toLowerCase().includes(q) ||
        l.action.toLowerCase().includes(q) ||
        (l.details ?? '').toLowerCase().includes(q)
    );
  }, [logs, logQuery]);

  async function handleSaveSmtp(e: React.FormEvent) {
    e.preventDefault();
    setSaving(true);
    setBanner(null);
    try {
      await apiFetch('/api/v1/admin/smtp', {
        method: 'PUT',
        body: JSON.stringify({
          host: host.trim(),
          port: Number(port),
          useTls,
          username: username.trim() || null,
          password: password || null,
          fromAddress: fromAddress.trim(),
          fromName: fromName.trim() || 'OpenServerMonitor',
        }),
      });
      setHasPassword(hasPassword || Boolean(password));
      setPassword('');
      setBanner({ kind: 'ok', text: 'SMTP settings saved securely (password encrypted at rest).' });
    } catch (err) {
      setBanner({ kind: 'err', text: (err as Error).message });
    } finally {
      setSaving(false);
    }
  }

  async function handleSendTest(e: React.FormEvent) {
    e.preventDefault();
    setTesting(true);
    setBanner(null);
    try {
      await apiFetch('/api/v1/admin/smtp/test', {
        method: 'POST',
        body: JSON.stringify({ toAddress: testTo.trim() }),
      });
      setBanner({ kind: 'ok', text: `Test email sent to ${testTo.trim()}.` });
    } catch (err) {
      setBanner({ kind: 'err', text: (err as Error).message });
    } finally {
      setTesting(false);
    }
  }

  return (
    <div className="space-y-4">
      {banner && (
        <div
          className={`flex items-center justify-between rounded-lg border px-4 py-2.5 text-xs ${
            banner.kind === 'ok'
              ? 'border-emerald-500/40 bg-emerald-500/10 text-emerald-400'
              : 'border-rose-500/40 bg-rose-500/10 text-rose-400'
          }`}
        >
          <span>{banner.text}</span>
          <button onClick={() => setBanner(null)}><X className="h-3.5 w-3.5" /></button>
        </div>
      )}

      <div className="flex gap-1 border-b border-slate-200 dark:border-slate-800">
        <button
          onClick={() => setTab('smtp')}
          className={`inline-flex items-center gap-1.5 px-3 py-2 text-xs font-medium border-b-2 transition ${
            tab === 'smtp' ? 'border-indigo-500 text-indigo-400' : 'border-transparent text-slate-500 hover:text-slate-200'
          }`}
        >
          <Mail className="h-3.5 w-3.5" /> SMTP Configuration
        </button>
        <button
          onClick={() => setTab('audit')}
          className={`inline-flex items-center gap-1.5 px-3 py-2 text-xs font-medium border-b-2 transition ${
            tab === 'audit' ? 'border-indigo-500 text-indigo-400' : 'border-transparent text-slate-500 hover:text-slate-200'
          }`}
        >
          <History className="h-3.5 w-3.5" /> Audit Logs
        </button>
      </div>

      {tab === 'smtp' && (
        <div className="grid grid-cols-1 lg:grid-cols-3 gap-4">
          <form onSubmit={handleSaveSmtp} className="lg:col-span-2 rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-5 space-y-4 text-xs">
            <div>
              <h3 className="text-sm font-semibold">Outgoing Mail Server (SMTP)</h3>
              <p className="text-[11px] text-slate-500 mt-0.5">Used by OpenServerMonitor Manager to send throttled alert emails.</p>
            </div>

            <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
              <div>
                <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">SMTP Host *</label>
                <input required value={host} onChange={(e) => setHost(e.target.value)} placeholder="smtp.example.com" className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2" />
              </div>
              <div>
                <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">Port *</label>
                <input type="number" required value={port} onChange={(e) => setPort(Number(e.target.value))} className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2 font-mono-metric" />
              </div>
              <div>
                <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">Username</label>
                <input value={username} onChange={(e) => setUsername(e.target.value)} placeholder="Optional" className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2" />
              </div>
              <div>
                <div className="flex items-center justify-between mb-1">
                  <label className="text-[11px] font-medium text-slate-500 dark:text-slate-400">Password</label>
                  {hasPassword && <span className="text-[10px] text-emerald-400">Stored & encrypted</span>}
                </div>
                <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} placeholder={hasPassword ? 'Leave blank to keep existing' : 'Optional'} className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2" />
              </div>
              <div>
                <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">From Email Address *</label>
                <input required type="email" value={fromAddress} onChange={(e) => setFromAddress(e.target.value)} placeholder="alerts@example.com" className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2" />
              </div>
              <div>
                <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">From Display Name</label>
                <input value={fromName} onChange={(e) => setFromName(e.target.value)} placeholder="OpenServerMonitor" className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2" />
              </div>
            </div>

            <label className="inline-flex items-center gap-2 font-medium">
              <input type="checkbox" checked={useTls} onChange={(e) => setUseTls(e.target.checked)} />
              Use STARTTLS encryption
            </label>

            <div>
              <button type="submit" disabled={saving} className="rounded-md bg-indigo-600 px-4 py-2 font-medium text-white hover:bg-indigo-500 disabled:opacity-60">
                {saving ? 'Saving...' : 'Save SMTP Settings'}
              </button>
            </div>
          </form>

          <form onSubmit={handleSendTest} className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-5 space-y-3 text-xs h-fit">
            <h3 className="text-sm font-semibold">Send Test Email</h3>
            <p className="text-[11px] text-slate-500">Verify your saved SMTP settings. For local dev, check Mailpit at <code className="font-mono-metric">http://localhost:8025</code>.</p>
            <div>
              <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">Recipient Email *</label>
              <input required type="email" value={testTo} onChange={(e) => setTestTo(e.target.value)} placeholder="you@company.com" className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2" />
            </div>
            <button type="submit" disabled={testing} className="w-full inline-flex items-center justify-center gap-1.5 rounded-md border border-slate-300 dark:border-slate-700 px-3 py-2 hover:bg-slate-100 dark:hover:bg-slate-800 disabled:opacity-60">
              <Send className="h-3.5 w-3.5" /> {testing ? 'Sending...' : 'Send Test Email'}
            </button>
          </form>
        </div>
      )}

      {tab === 'audit' && (
        <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 overflow-hidden space-y-3">
          <div className="p-4 border-b border-slate-200 dark:border-slate-800 flex items-center justify-between gap-2">
            <h3 className="text-sm font-semibold">Recent Admin & PowerUser Actions</h3>
            <div className="relative">
              <Search className="h-3.5 w-3.5 text-slate-400 absolute left-2.5 top-2" />
              <input value={logQuery} onChange={(e) => setLogQuery(e.target.value)} placeholder="Filter logs..." className="w-56 rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 pl-8 pr-2.5 py-1 text-xs" />
            </div>
          </div>
          <div className="overflow-x-auto">
            <table className="w-full text-left text-xs font-mono-metric">
              <thead className="border-b border-slate-200 dark:border-slate-800 bg-slate-50 dark:bg-slate-950/60 font-sans text-[11px] uppercase text-slate-500">
                <tr>
                  <th className="py-2.5 px-4">Timestamp (UTC)</th>
                  <th className="py-2.5 px-3">User</th>
                  <th className="py-2.5 px-3">Action</th>
                  <th className="py-2.5 px-3">Target</th>
                  <th className="py-2.5 px-4">Details</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100 dark:divide-slate-800/70">
                {filteredLogs.length === 0 ? (
                  <tr><td colSpan={5} className="p-6 text-center font-sans text-slate-500">No audit logs found.</td></tr>
                ) : filteredLogs.map((l) => (
                  <tr key={l.id}>
                    <td className="py-2 px-4 text-slate-500 whitespace-nowrap">{new Date(l.occurredAtUtc).toISOString().replace('T', ' ').slice(0, 19)}</td>
                    <td className="py-2 px-3">{l.userEmail}</td>
                    <td className="py-2 px-3 text-indigo-400">{l.action}</td>
                    <td className="py-2 px-3">{l.targetType}</td>
                    <td className="py-2 px-4 text-slate-400 font-sans">{l.details}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}
    </div>
  );
}
