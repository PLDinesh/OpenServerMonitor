import { useCallback, useEffect, useMemo, useState } from 'react';
import {
  Activity,
  Check,
  Copy,
  KeyRound,
  Pencil,
  Plus,
  Search,
  Trash2,
  X,
} from 'lucide-react';
import { apiFetch } from '../api';
import type { GroupsResponse, ServerDetail } from '../types';

interface ServerManagementViewProps {
  groupsData: GroupsResponse;
  onRefreshGroups: () => void;
  onOpenTelemetry: (serverId: string) => void;
  initialEditServerId?: string | null;
  onClearInitialEdit?: () => void;
}

type EditTab = 'general' | 'thresholds' | 'notifications' | 'key';

export function ServerManagementView({
  groupsData,
  onRefreshGroups,
  onOpenTelemetry,
  initialEditServerId,
  onClearInitialEdit,
}: ServerManagementViewProps) {
  const [servers, setServers] = useState<ServerDetail[]>([]);
  const [loading, setLoading] = useState(true);
  const [search, setSearch] = useState('');
  const [groupFilter, setGroupFilter] = useState('all');
  const [statusFilter, setStatusFilter] = useState('all');
  const [banner, setBanner] = useState<{ kind: 'ok' | 'err'; text: string } | null>(null);
  const [copiedId, setCopiedId] = useState<string | null>(null);

  // Register modal
  const [showRegister, setShowRegister] = useState(false);
  const [regHostname, setRegHostname] = useState('');
  const [regDisplayName, setRegDisplayName] = useState('');
  const [regGroupId, setRegGroupId] = useState('');
  const [regInterval, setRegInterval] = useState(15);
  const [regPublicKey, setRegPublicKey] = useState('');
  const [regCreatedId, setRegCreatedId] = useState<string | null>(null);
  const [regBusy, setRegBusy] = useState(false);

  // Edit modal
  const [editing, setEditing] = useState<ServerDetail | null>(null);
  const [editTab, setEditTab] = useState<EditTab>('general');
  const [edDisplayName, setEdDisplayName] = useState('');
  const [edGroupId, setEdGroupId] = useState('');
  const [edInterval, setEdInterval] = useState(15);
  const [edExcludedDisks, setEdExcludedDisks] = useState('');
  const [edLogEnabled, setEdLogEnabled] = useState(true);
  const [edMinLogLevel, setEdMinLogLevel] = useState('Warning');
  const [edCpu, setEdCpu] = useState(90);
  const [edMem, setEdMem] = useState(90);
  const [edDisk, setEdDisk] = useState(85);
  const [edGoogleChat, setEdGoogleChat] = useState('');
  const [edClearGoogleChat, setEdClearGoogleChat] = useState(false);
  const [edTeams, setEdTeams] = useState('');
  const [edClearTeams, setEdClearTeams] = useState(false);
  const [edEmailEnabled, setEdEmailEnabled] = useState(false);
  const [edEmailRecipients, setEdEmailRecipients] = useState('');
  const [edNewKey, setEdNewKey] = useState('');
  const [editBusy, setEditBusy] = useState(false);

  const loadServers = useCallback(async () => {
    setLoading(true);
    try {
      const list = await apiFetch<ServerDetail[]>('/api/v1/servers');
      setServers(list);
    } catch (err) {
      setBanner({ kind: 'err', text: (err as Error).message });
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    loadServers();
  }, [loadServers]);

  const openEdit = useCallback((srv: ServerDetail, tab: EditTab = 'general') => {
    setEditing(srv);
    setEditTab(tab);
    setEdDisplayName(srv.displayName);
    setEdGroupId(srv.groupId ?? '');
    setEdInterval(srv.collectionIntervalSeconds);
    setEdExcludedDisks((srv.excludedDisks ?? []).join(', '));
    setEdLogEnabled(srv.logCollectionEnabled ?? true);
    setEdMinLogLevel(srv.minLogLevel ?? 'Warning');
    setEdCpu(srv.cpuAlertThreshold);
    setEdMem(srv.memoryAlertThreshold);
    setEdDisk(srv.diskAlertThreshold);
    setEdGoogleChat('');
    setEdClearGoogleChat(false);
    setEdTeams('');
    setEdClearTeams(false);
    setEdEmailEnabled(srv.emailAlertsEnabled);
    setEdEmailRecipients(srv.emailRecipients ?? '');
    setEdNewKey('');
  }, []);

  useEffect(() => {
    if (initialEditServerId && servers.length > 0) {
      const target = servers.find((s) => s.id === initialEditServerId);
      if (target) {
        openEdit(target, 'general');
      }
      onClearInitialEdit?.();
    }
  }, [initialEditServerId, servers, openEdit, onClearInitialEdit]);

  const copyText = (key: string, text: string) => {
    navigator.clipboard.writeText(text).catch(() => {});
    setCopiedId(key);
    window.setTimeout(() => setCopiedId(null), 1500);
  };

  const filtered = useMemo(() => {
    const q = search.trim().toLowerCase();
    return servers.filter((s) => {
      if (groupFilter === 'ungrouped' && s.groupId) return false;
      if (groupFilter !== 'all' && groupFilter !== 'ungrouped' && s.groupId !== groupFilter) return false;
      if (statusFilter !== 'all' && s.status !== statusFilter) return false;
      if (q && !s.displayName.toLowerCase().includes(q) && !s.hostname.toLowerCase().includes(q)) return false;
      return true;
    });
  }, [servers, search, groupFilter, statusFilter]);

  async function handleRegister(e: React.FormEvent) {
    e.preventDefault();
    setRegBusy(true);
    setBanner(null);
    try {
      const created = await apiFetch<{ id: string }>('/api/v1/servers', {
        method: 'POST',
        body: JSON.stringify({
          hostname: regHostname.trim(),
          displayName: regDisplayName.trim() || regHostname.trim(),
          publicKey: regPublicKey.trim(),
          groupId: regGroupId || null,
          collectionIntervalSeconds: Number(regInterval) || 15,
        }),
      });
      setRegCreatedId(created.id);
      await loadServers();
      onRefreshGroups();
    } catch (err) {
      setBanner({ kind: 'err', text: (err as Error).message });
    } finally {
      setRegBusy(false);
    }
  }

  function resetRegisterModal() {
    setShowRegister(false);
    setRegHostname('');
    setRegDisplayName('');
    setRegGroupId('');
    setRegInterval(15);
    setRegPublicKey('');
    setRegCreatedId(null);
  }

  async function handleSaveEdit(e: React.FormEvent) {
    e.preventDefault();
    if (!editing) return;
    setEditBusy(true);
    setBanner(null);
    try {
      const excludedDisks = edExcludedDisks
        .split(',')
        .map((x) => x.trim())
        .filter(Boolean);

      const payload: Record<string, unknown> = {
        displayName: edDisplayName.trim(),
        groupId: edGroupId || null,
        clearGroup: !edGroupId,
        collectionIntervalSeconds: Number(edInterval) || 15,
        excludedDisks,
        logCollectionEnabled: edLogEnabled,
        minLogLevel: edMinLogLevel,
        cpuAlertThreshold: Number(edCpu),
        memoryAlertThreshold: Number(edMem),
        diskAlertThreshold: Number(edDisk),
        emailAlertsEnabled: edEmailEnabled,
        emailRecipients: edEmailRecipients.trim(),
      };

      if (edClearGoogleChat) payload.googleChatWebhook = '';
      else if (edGoogleChat.trim()) payload.googleChatWebhook = edGoogleChat.trim();

      if (edClearTeams) payload.teamsWebhook = '';
      else if (edTeams.trim()) payload.teamsWebhook = edTeams.trim();

      await apiFetch(`/api/v1/servers/${editing.id}`, {
        method: 'PUT',
        body: JSON.stringify(payload),
      });

      setBanner({ kind: 'ok', text: `Saved settings for ${edDisplayName.trim()}.` });
      setEditing(null);
      await loadServers();
      onRefreshGroups();
    } catch (err) {
      setBanner({ kind: 'err', text: (err as Error).message });
    } finally {
      setEditBusy(false);
    }
  }

  async function handleRotateKey() {
    if (!editing || !edNewKey.trim()) return;
    setEditBusy(true);
    setBanner(null);
    try {
      await apiFetch(`/api/v1/servers/${editing.id}/rotate-key`, {
        method: 'POST',
        body: JSON.stringify({ newPublicKey: edNewKey.trim() }),
      });
      setBanner({ kind: 'ok', text: `Pending public key staged for ${editing.displayName}.` });
      setEdNewKey('');
      setEditing({ ...editing, hasPendingKey: true });
      await loadServers();
    } catch (err) {
      setBanner({ kind: 'err', text: (err as Error).message });
    } finally {
      setEditBusy(false);
    }
  }

  async function handleDelete(srv: ServerDetail) {
    if (!window.confirm(`Delete server "${srv.displayName}" (${srv.hostname})? This stops ingestion and removes its alert history.`)) {
      return;
    }
    try {
      await apiFetch(`/api/v1/servers/${srv.id}`, { method: 'DELETE' });
      setBanner({ kind: 'ok', text: `Deleted ${srv.displayName}.` });
      await loadServers();
      onRefreshGroups();
    } catch (err) {
      setBanner({ kind: 'err', text: (err as Error).message });
    }
  }

  const statusBadge = (status: string) =>
    status === 'Online'
      ? 'bg-emerald-500/15 text-emerald-400 border-emerald-500/30'
      : status === 'Warning'
        ? 'bg-amber-500/15 text-amber-400 border-amber-500/30'
        : status === 'Critical' || status === 'Offline'
          ? 'bg-rose-500/15 text-rose-400 border-rose-500/30'
          : 'bg-slate-700/50 text-slate-300 border-slate-600';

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
          <button onClick={() => setBanner(null)} className="ml-4 opacity-70 hover:opacity-100">
            <X className="h-3.5 w-3.5" />
          </button>
        </div>
      )}

      {/* Toolbar */}
      <div className="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4">
        <div className="flex flex-wrap items-center gap-2.5">
          <div className="relative">
            <Search className="h-3.5 w-3.5 text-slate-400 absolute left-2.5 top-2.5" />
            <input
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              placeholder="Search name or hostname..."
              className="w-60 rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 pl-8 pr-3 py-1.5 text-xs focus:outline-none focus:ring-1 focus:ring-indigo-500"
            />
          </div>
          <select
            value={groupFilter}
            onChange={(e) => setGroupFilter(e.target.value)}
            className="rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-2.5 py-1.5 text-xs"
          >
            <option value="all">All Groups</option>
            <option value="ungrouped">Ungrouped</option>
            {groupsData.groups.map((g) => (
              <option key={g.id} value={g.id}>{g.name}</option>
            ))}
          </select>
          <select
            value={statusFilter}
            onChange={(e) => setStatusFilter(e.target.value)}
            className="rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-2.5 py-1.5 text-xs"
          >
            <option value="all">All Statuses</option>
            <option value="Online">Online</option>
            <option value="Warning">Warning</option>
            <option value="Critical">Critical</option>
            <option value="Offline">Offline</option>
            <option value="Pending">Pending</option>
          </select>
        </div>

        <button
          onClick={() => setShowRegister(true)}
          className="inline-flex items-center gap-1.5 rounded-md bg-indigo-600 px-3.5 py-1.5 text-xs font-medium text-white hover:bg-indigo-500 transition"
        >
          <Plus className="h-3.5 w-3.5" /> Register Server
        </button>
      </div>

      {/* Inventory Table */}
      <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 overflow-hidden">
        <div className="overflow-x-auto">
          <table className="w-full text-left text-xs">
            <thead className="border-b border-slate-200 dark:border-slate-800 bg-slate-50 dark:bg-slate-950/60 text-[11px] uppercase tracking-wider text-slate-500">
              <tr>
                <th className="py-3 px-4">Server</th>
                <th className="py-3 px-3">Status</th>
                <th className="py-3 px-3">Group</th>
                <th className="py-3 px-3">Platform</th>
                <th className="py-3 px-3">Interval</th>
                <th className="py-3 px-3">Thresholds (C/M/D)</th>
                <th className="py-3 px-3">Last Seen</th>
                <th className="py-3 px-4 text-right">Actions</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-100 dark:divide-slate-800/70">
              {loading ? (
                <tr><td colSpan={8} className="p-8 text-center text-slate-500">Loading servers...</td></tr>
              ) : filtered.length === 0 ? (
                <tr>
                  <td colSpan={8} className="p-8 text-center text-slate-500">
                    No servers match your filters. Click <strong>Register Server</strong> to add one.
                  </td>
                </tr>
              ) : filtered.map((s) => (
                <tr key={s.id} className="hover:bg-slate-50 dark:hover:bg-slate-800/40 transition">
                  <td className="py-3 px-4">
                    <div className="font-medium text-slate-900 dark:text-slate-100 flex items-center gap-2">
                      {s.displayName}
                      {s.hasPendingKey && (
                        <span className="rounded bg-amber-500/15 px-1.5 py-0.5 text-[10px] text-amber-400">Key Rotating</span>
                      )}
                    </div>
                    <div className="font-mono-metric text-[11px] text-slate-500">{s.hostname}</div>
                  </td>
                  <td className="py-3 px-3">
                    <span className={`inline-flex items-center rounded-full border px-2 py-0.5 text-[11px] font-medium ${statusBadge(s.status)}`}>
                      {s.status}
                    </span>
                  </td>
                  <td className="py-3 px-3 text-slate-500 dark:text-slate-300">{s.groupName ?? 'Ungrouped'}</td>
                  <td className="py-3 px-3">
                    <span className="font-mono-metric text-[11px]">{s.osType}</span>
                    {s.isAws && <span className="ml-1.5 rounded bg-amber-500/15 px-1.5 py-0.5 text-[10px] text-amber-400">AWS</span>}
                  </td>
                  <td className="py-3 px-3 font-mono-metric">{s.collectionIntervalSeconds}s</td>
                  <td className="py-3 px-3 font-mono-metric text-slate-400">
                    {s.cpuAlertThreshold}% / {s.memoryAlertThreshold}% / {s.diskAlertThreshold}%
                  </td>
                  <td className="py-3 px-3 font-mono-metric text-[11px] text-slate-500">
                    {s.lastSeenUtc ? new Date(s.lastSeenUtc).toLocaleString() : 'Never'}
                  </td>
                  <td className="py-3 px-4 text-right">
                    <div className="inline-flex items-center gap-1">
                      <button
                        onClick={() => onOpenTelemetry(s.id)}
                        title="Open Telemetry"
                        className="rounded p-1.5 text-slate-400 hover:bg-slate-200 dark:hover:bg-slate-700 hover:text-sky-400"
                      >
                        <Activity className="h-3.5 w-3.5" />
                      </button>
                      <button
                        onClick={() => openEdit(s, 'general')}
                        title="Edit Server"
                        className="rounded p-1.5 text-slate-400 hover:bg-slate-200 dark:hover:bg-slate-700 hover:text-indigo-400"
                      >
                        <Pencil className="h-3.5 w-3.5" />
                      </button>
                      <button
                        onClick={() => openEdit(s, 'key')}
                        title="Rotate Public Key"
                        className="rounded p-1.5 text-slate-400 hover:bg-slate-200 dark:hover:bg-slate-700 hover:text-amber-400"
                      >
                        <KeyRound className="h-3.5 w-3.5" />
                      </button>
                      <button
                        onClick={() => handleDelete(s)}
                        title="Delete Server"
                        className="rounded p-1.5 text-slate-400 hover:bg-slate-200 dark:hover:bg-slate-700 hover:text-rose-400"
                      >
                        <Trash2 className="h-3.5 w-3.5" />
                      </button>
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      {/* Register Server Modal */}
      {showRegister && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/60 p-4">
          <div className="w-full max-w-xl rounded-xl border border-slate-200 dark:border-slate-700 bg-white dark:bg-slate-900 shadow-2xl">
            <div className="flex items-center justify-between border-b border-slate-200 dark:border-slate-800 px-5 py-3.5">
              <h3 className="text-sm font-semibold">Register New Server</h3>
              <button onClick={resetRegisterModal} className="text-slate-400 hover:text-slate-200"><X className="h-4 w-4" /></button>
            </div>

            {regCreatedId ? (
              <div className="p-5 space-y-4 text-xs">
                <div className="rounded-lg border border-emerald-500/40 bg-emerald-500/10 p-3 text-emerald-400">
                  Server registered! Copy the <strong>Agent ID</strong> below into the agent's configuration.
                </div>
                <div>
                  <label className="block text-[11px] font-medium text-slate-400 mb-1">Agent ID</label>
                  <div className="flex gap-2">
                    <input readOnly value={regCreatedId} className="flex-1 rounded-md border border-slate-300 dark:border-slate-700 bg-slate-100 dark:bg-slate-950 px-3 py-2 font-mono-metric" />
                    <button
                      onClick={() => copyText('agentId', regCreatedId)}
                      className="inline-flex items-center gap-1 rounded-md border border-slate-300 dark:border-slate-700 px-3 py-2 hover:bg-slate-100 dark:hover:bg-slate-800"
                    >
                      {copiedId === 'agentId' ? <Check className="h-3.5 w-3.5 text-emerald-400" /> : <Copy className="h-3.5 w-3.5" />} Copy
                    </button>
                  </div>
                </div>
                <div>
                  <label className="block text-[11px] font-medium text-slate-400 mb-1">Example Environment Variables</label>
                  <pre className="rounded-md bg-slate-950 p-3 font-mono-metric text-[11px] text-slate-300 overflow-x-auto">
{`Agent__ManagerUrl=https://your-manager:5100
Agent__AgentId=${regCreatedId}`}
                  </pre>
                </div>
                <div className="flex justify-end">
                  <button onClick={resetRegisterModal} className="rounded-md bg-indigo-600 px-4 py-1.5 text-white hover:bg-indigo-500">Done</button>
                </div>
              </div>
            ) : (
              <form onSubmit={handleRegister} className="p-5 space-y-4 text-xs">
                <div className="rounded-lg bg-slate-100 dark:bg-slate-950 p-3 space-y-1.5">
                  <div className="font-medium text-slate-700 dark:text-slate-200">Step 1: Generate an Ed25519 key pair on the server</div>
                  <div className="flex items-center justify-between gap-2">
                    <code className="font-mono-metric text-[11px] text-sky-400">openservermonitor-agent init</code>
                    <button
                      type="button"
                      onClick={() => copyText('initCmd', 'openservermonitor-agent init')}
                      className="text-slate-400 hover:text-slate-200"
                    >
                      {copiedId === 'initCmd' ? <Check className="h-3.5 w-3.5 text-emerald-400" /> : <Copy className="h-3.5 w-3.5" />}
                    </button>
                  </div>
                </div>

                <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
                  <div>
                    <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">Hostname *</label>
                    <input required value={regHostname} onChange={(e) => setRegHostname(e.target.value)} placeholder="prod-web-01" className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2" />
                  </div>
                  <div>
                    <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">Display Name</label>
                    <input value={regDisplayName} onChange={(e) => setRegDisplayName(e.target.value)} placeholder="Production Web 01" className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2" />
                  </div>
                  <div>
                    <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">Group</label>
                    <select value={regGroupId} onChange={(e) => setRegGroupId(e.target.value)} className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2">
                      <option value="">No Group (Ungrouped)</option>
                      {groupsData.groups.map((g) => <option key={g.id} value={g.id}>{g.name}</option>)}
                    </select>
                  </div>
                  <div>
                    <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">Collection Interval (seconds)</label>
                    <input type="number" min={5} value={regInterval} onChange={(e) => setRegInterval(Number(e.target.value))} className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2 font-mono-metric" />
                  </div>
                  <div className="sm:col-span-2">
                    <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">Ed25519 Public Key (Base64) *</label>
                    <input required value={regPublicKey} onChange={(e) => setRegPublicKey(e.target.value)} placeholder="Paste the Public Key printed by 'openservermonitor-agent init'" className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2 font-mono-metric" />
                  </div>
                </div>

                <div className="flex justify-end gap-2 pt-2 border-t border-slate-200 dark:border-slate-800">
                  <button type="button" onClick={resetRegisterModal} className="rounded-md border border-slate-300 dark:border-slate-700 px-3.5 py-1.5 hover:bg-slate-100 dark:hover:bg-slate-800">Cancel</button>
                  <button type="submit" disabled={regBusy} className="rounded-md bg-indigo-600 px-4 py-1.5 font-medium text-white hover:bg-indigo-500 disabled:opacity-60">
                    {regBusy ? 'Registering...' : 'Register Server'}
                  </button>
                </div>
              </form>
            )}
          </div>
        </div>
      )}

      {/* Edit Server Modal */}
      {editing && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/60 p-4">
          <div className="w-full max-w-2xl rounded-xl border border-slate-200 dark:border-slate-700 bg-white dark:bg-slate-900 shadow-2xl">
            <div className="flex items-center justify-between border-b border-slate-200 dark:border-slate-800 px-5 py-3.5">
              <div>
                <h3 className="text-sm font-semibold">Configure Server: {editing.displayName}</h3>
                <p className="font-mono-metric text-[11px] text-slate-500">{editing.hostname} · ID: {editing.id}</p>
              </div>
              <button onClick={() => setEditing(null)} className="text-slate-400 hover:text-slate-200"><X className="h-4 w-4" /></button>
            </div>

            <div className="flex gap-1 border-b border-slate-200 dark:border-slate-800 px-5 pt-2 text-xs">
              {([
                ['general', 'General'],
                ['thresholds', 'Alert Thresholds'],
                ['notifications', 'Notifications'],
                ['key', 'Key Rotation'],
              ] as [EditTab, string][]).map(([k, label]) => (
                <button
                  key={k}
                  type="button"
                  onClick={() => setEditTab(k)}
                  className={`px-3 py-2 font-medium border-b-2 transition ${
                    editTab === k ? 'border-indigo-500 text-indigo-400' : 'border-transparent text-slate-500 hover:text-slate-200'
                  }`}
                >
                  {label}
                </button>
              ))}
            </div>

            <form onSubmit={handleSaveEdit} className="p-5 space-y-4 text-xs">
              {editTab === 'general' && (
                <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
                  <div>
                    <label className="block text-[11px] font-medium text-slate-400 mb-1">Display Name</label>
                    <input required value={edDisplayName} onChange={(e) => setEdDisplayName(e.target.value)} className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2" />
                  </div>
                  <div>
                    <label className="block text-[11px] font-medium text-slate-400 mb-1">Group</label>
                    <select value={edGroupId} onChange={(e) => setEdGroupId(e.target.value)} className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2">
                      <option value="">No Group (Ungrouped)</option>
                      {groupsData.groups.map((g) => <option key={g.id} value={g.id}>{g.name}</option>)}
                    </select>
                  </div>
                  <div>
                    <label className="block text-[11px] font-medium text-slate-400 mb-1">Collection Interval (seconds)</label>
                    <input type="number" min={5} value={edInterval} onChange={(e) => setEdInterval(Number(e.target.value))} className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2 font-mono-metric" />
                  </div>
                  <div>
                    <label className="block text-[11px] font-medium text-slate-400 mb-1">Excluded Disks (comma-separated)</label>
                    <input value={edExcludedDisks} onChange={(e) => setEdExcludedDisks(e.target.value)} placeholder="/tmp, D:\" className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2 font-mono-metric" />
                  </div>
                  <div className="sm:col-span-2 pt-3 border-t border-slate-200 dark:border-slate-800 grid grid-cols-1 sm:grid-cols-2 gap-3 items-center">
                    <label className="flex items-center gap-2 font-medium">
                      <input type="checkbox" checked={edLogEnabled} onChange={(e) => setEdLogEnabled(e.target.checked)} />
                      Collect System Logs (Event Log / journald, read-only)
                    </label>
                    <div>
                      <label className="block text-[11px] font-medium text-slate-400 mb-1">Minimum Log Severity</label>
                      <select value={edMinLogLevel} onChange={(e) => setEdMinLogLevel(e.target.value)} className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2">
                        <option value="Critical">Critical only</option>
                        <option value="Error">Error & Critical</option>
                        <option value="Warning">Warning, Error & Critical (default)</option>
                        <option value="Information">Information and above</option>
                      </select>
                    </div>
                  </div>
                </div>
              )}

              {editTab === 'thresholds' && (
                <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
                  <div>
                    <label className="block text-[11px] font-medium text-slate-400 mb-1">CPU Alert Threshold (%)</label>
                    <input type="number" min={1} max={100} value={edCpu} onChange={(e) => setEdCpu(Number(e.target.value))} className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2 font-mono-metric" />
                  </div>
                  <div>
                    <label className="block text-[11px] font-medium text-slate-400 mb-1">Memory Alert Threshold (%)</label>
                    <input type="number" min={1} max={100} value={edMem} onChange={(e) => setEdMem(Number(e.target.value))} className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2 font-mono-metric" />
                  </div>
                  <div>
                    <label className="block text-[11px] font-medium text-slate-400 mb-1">Disk Alert Threshold (%)</label>
                    <input type="number" min={1} max={100} value={edDisk} onChange={(e) => setEdDisk(Number(e.target.value))} className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2 font-mono-metric" />
                  </div>
                </div>
              )}

              {editTab === 'notifications' && (
                <div className="space-y-3">
                  <div>
                    <div className="flex items-center justify-between mb-1">
                      <label className="text-[11px] font-medium text-slate-400">Google Chat Webhook URL (1m throttle, threaded)</label>
                      {editing.hasGoogleChatWebhook && !edClearGoogleChat && (
                        <button type="button" onClick={() => setEdClearGoogleChat(true)} className="text-[10px] text-rose-400 hover:underline">
                          Configured — Clear
                        </button>
                      )}
                    </div>
                    <input
                      value={edGoogleChat}
                      onChange={(e) => { setEdGoogleChat(e.target.value); setEdClearGoogleChat(false); }}
                      placeholder={editing.hasGoogleChatWebhook ? 'Leave blank to keep existing webhook' : 'https://chat.googleapis.com/v1/spaces/...'}
                      className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2 font-mono-metric"
                    />
                  </div>
                  <div>
                    <div className="flex items-center justify-between mb-1">
                      <label className="text-[11px] font-medium text-slate-400">Microsoft Teams Webhook URL (1m throttle, Adaptive Card)</label>
                      {editing.hasTeamsWebhook && !edClearTeams && (
                        <button type="button" onClick={() => setEdClearTeams(true)} className="text-[10px] text-rose-400 hover:underline">
                          Configured — Clear
                        </button>
                      )}
                    </div>
                    <input
                      value={edTeams}
                      onChange={(e) => { setEdTeams(e.target.value); setEdClearTeams(false); }}
                      placeholder={editing.hasTeamsWebhook ? 'Leave blank to keep existing webhook' : 'https://...webhook.office.com/...'}
                      className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2 font-mono-metric"
                    />
                  </div>
                  <div className="pt-2 border-t border-slate-200 dark:border-slate-800 space-y-2">
                    <label className="flex items-center gap-2 font-medium">
                      <input type="checkbox" checked={edEmailEnabled} onChange={(e) => setEdEmailEnabled(e.target.checked)} />
                      Enable Email Alerts (5m throttle, uses System SMTP)
                    </label>
                    <input
                      value={edEmailRecipients}
                      onChange={(e) => setEdEmailRecipients(e.target.value)}
                      placeholder="ops@company.com, oncall@company.com"
                      className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2"
                    />
                  </div>
                </div>
              )}

              {editTab === 'key' && (
                <div className="space-y-3">
                  <div>
                    <label className="block text-[11px] font-medium text-slate-400 mb-1">Current Active Public Key</label>
                    <div className="flex gap-2">
                      <input readOnly value={editing.publicKey} className="flex-1 rounded-md border border-slate-300 dark:border-slate-700 bg-slate-100 dark:bg-slate-950 px-3 py-2 font-mono-metric text-[11px]" />
                      <button type="button" onClick={() => copyText('pubKey', editing.publicKey)} className="rounded-md border border-slate-300 dark:border-slate-700 px-3 py-2">
                        {copiedId === 'pubKey' ? <Check className="h-3.5 w-3.5 text-emerald-400" /> : <Copy className="h-3.5 w-3.5" />}
                      </button>
                    </div>
                  </div>
                  {editing.hasPendingKey && (
                    <div className="rounded-md border border-amber-500/40 bg-amber-500/10 p-2.5 text-amber-400">
                      A pending public key is staged. It will automatically become active on the agent's next signed push.
                    </div>
                  )}
                  <div className="rounded-md bg-slate-100 dark:bg-slate-950 p-2.5 font-mono-metric text-[11px] text-sky-400">
                    openservermonitor-agent rotate-key
                  </div>
                  <div>
                    <label className="block text-[11px] font-medium text-slate-400 mb-1">New Ed25519 Public Key (Zero-Downtime Rotation)</label>
                    <div className="flex gap-2">
                      <input value={edNewKey} onChange={(e) => setEdNewKey(e.target.value)} placeholder="Paste new Base64 public key" className="flex-1 rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2 font-mono-metric" />
                      <button type="button" disabled={editBusy || !edNewKey.trim()} onClick={handleRotateKey} className="rounded-md bg-amber-600 px-3.5 py-2 text-white hover:bg-amber-500 disabled:opacity-50">
                        Stage Key
                      </button>
                    </div>
                  </div>
                </div>
              )}

              <div className="flex justify-end gap-2 pt-3 border-t border-slate-200 dark:border-slate-800">
                <button type="button" onClick={() => setEditing(null)} className="rounded-md border border-slate-300 dark:border-slate-700 px-3.5 py-1.5 hover:bg-slate-100 dark:hover:bg-slate-800">Cancel</button>
                {editTab !== 'key' && (
                  <button type="submit" disabled={editBusy} className="rounded-md bg-indigo-600 px-4 py-1.5 font-medium text-white hover:bg-indigo-500 disabled:opacity-60">
                    {editBusy ? 'Saving...' : 'Save Changes'}
                  </button>
                )}
              </div>
            </form>
          </div>
        </div>
      )}
    </div>
  );
}
