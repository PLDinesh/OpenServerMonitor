import { useEffect, useState } from 'react';
import { Download, Plus, KeyRound, Mail, Trash2 } from 'lucide-react';
import { apiFetch } from '../api';
import type { GroupsResponse, UserRole } from '../types';

interface ManagementViewProps {
  mode: 'installers' | 'groups' | 'admin';
  userRole: UserRole;
  groupsData: GroupsResponse;
  onRefreshGroups: () => void;
}

export function ManagementViews({ mode, userRole, groupsData, onRefreshGroups }: ManagementViewProps) {
  const [installers, setInstallers] = useState<{ name: string; sizeBytes: number; sha256: string; downloadUrl: string }[]>([]);
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');

  // Agent Registration form
  const [hostname, setHostname] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [publicKey, setPublicKey] = useState('');
  const [groupId, setGroupId] = useState('');

  // Group form
  const [groupName, setGroupName] = useState('');
  const [groupTag, setGroupTag] = useState('');

  // SMTP form
  const [smtpHost, setSmtpHost] = useState('');
  const [smtpPort, setSmtpPort] = useState(587);
  const [smtpUseTls, setSmtpUseTls] = useState(true);
  const [smtpUser, setSmtpUser] = useState('');
  const [smtpPassword, setSmtpPassword] = useState('');
  const [smtpFrom, setSmtpFrom] = useState('alerts@example.com');
  const [testTo, setTestTo] = useState('');

  // Invite form
  const [inviteEmail, setInviteEmail] = useState('');
  const [inviteRole, setInviteRole] = useState('ReadOnly');

  const canPower = userRole === 'PowerUser' || userRole === 'Admin';

  useEffect(() => {
    if (mode === 'installers') {
      apiFetch<{ files: typeof installers }>('/api/v1/installers')
        .then((r) => setInstallers(r.files))
        .catch(() => {});
    }
    if (mode === 'admin' && userRole === 'Admin') {
      apiFetch<{ host?: string; port?: number; useTls?: boolean; username?: string; fromAddress?: string }>('/api/v1/admin/smtp')
        .then((r) => {
          if (r.host) setSmtpHost(r.host);
          if (r.port) setSmtpPort(r.port);
          if (r.useTls !== undefined) setSmtpUseTls(r.useTls);
          if (r.username) setSmtpUser(r.username);
          if (r.fromAddress) setSmtpFrom(r.fromAddress);
        })
        .catch(() => {});
    }
  }, [mode, userRole]);

  async function registerAgent(e: React.FormEvent) {
    e.preventDefault();
    setError('');
    setMessage('');
    try {
      const created = await apiFetch<{ id: string }>('/api/v1/servers', {
        method: 'POST',
        body: JSON.stringify({
          hostname,
          displayName: displayName || hostname,
          publicKey,
          groupId: groupId || null,
        }),
      });
      setMessage(`Agent registered! Agent ID: ${created.id}`);
      setHostname(''); setDisplayName(''); setPublicKey('');
      onRefreshGroups();
    } catch (err) {
      setError((err as Error).message);
    }
  }

  async function createGroup(e: React.FormEvent) {
    e.preventDefault();
    setError('');
    setMessage('');
    try {
      await apiFetch('/api/v1/groups', {
        method: 'POST',
        body: JSON.stringify({ name: groupName, tag: groupTag || null }),
      });
      setGroupName(''); setGroupTag('');
      setMessage('Group created.');
      onRefreshGroups();
    } catch (err) {
      setError((err as Error).message);
    }
  }

  async function deleteGroup(id: string) {
    await apiFetch(`/api/v1/groups/${id}`, { method: 'DELETE' });
    onRefreshGroups();
  }

  async function saveSmtp(e: React.FormEvent) {
    e.preventDefault();
    setError(''); setMessage('');
    try {
      await apiFetch('/api/v1/admin/smtp', {
        method: 'PUT',
        body: JSON.stringify({ host: smtpHost, port: smtpPort, useTls: smtpUseTls, username: smtpUser || null, password: smtpPassword || null, fromAddress: smtpFrom }),
      });
      setMessage('SMTP settings saved securely.');
      setSmtpPassword('');
    } catch (err) {
      setError((err as Error).message);
    }
  }

  async function sendTestEmail() {
    setError(''); setMessage('');
    try {
      await apiFetch('/api/v1/admin/smtp/test', {
        method: 'POST',
        body: JSON.stringify({ toAddress: testTo }),
      });
      setMessage(`Test email sent to ${testTo}`);
    } catch (err) {
      setError((err as Error).message);
    }
  }

  async function inviteUser(e: React.FormEvent) {
    e.preventDefault();
    setError(''); setMessage('');
    try {
      const res = await apiFetch<{ token: string }>('/api/v1/admin/users/invite', {
        method: 'POST',
        body: JSON.stringify({ email: inviteEmail, role: inviteRole }),
      });
      setMessage(`Invite created! One-time token: ${res.token}`);
      setInviteEmail('');
    } catch (err) {
      setError((err as Error).message);
    }
  }

  return (
    <div className="space-y-4">
      {message && <div className="rounded border border-emerald-500/40 bg-emerald-500/10 p-3 text-xs text-emerald-400 font-mono-metric">{message}</div>}
      {error && <div className="rounded border border-rose-500/40 bg-rose-500/10 p-3 text-xs text-rose-400">{error}</div>}

      {mode === 'installers' && (
        <div className="space-y-4">
          <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-3">
            <h2 className="text-sm font-semibold flex items-center gap-2"><Download className="h-4 w-4 text-sky-400" /> Agent Installers</h2>
            {installers.length === 0 ? (
              <p className="text-xs text-slate-500">No installer binaries found in the server installers directory yet. Run CI/CD releases or mount installers to make downloads available.</p>
            ) : (
              <div className="space-y-2">
                {installers.map((f) => (
                  <div key={f.name} className="flex items-center justify-between rounded border border-slate-200 dark:border-slate-800 p-2.5 text-xs">
                    <div>
                      <div className="font-mono-metric font-medium">{f.name}</div>
                      <div className="font-mono-metric text-[10px] text-slate-500">SHA256: {f.sha256}</div>
                    </div>
                    <a href={f.downloadUrl} className="rounded bg-indigo-600 px-3 py-1 text-white hover:bg-indigo-500">Download</a>
                  </div>
                ))}
              </div>
            )}
            <pre className="rounded bg-slate-950 p-3 text-[11px] font-mono-metric text-slate-300 overflow-x-auto">
{`# Generate Ed25519 key pair on the target server:
openservermonitor-agent init`}
            </pre>
          </div>

          {canPower && (
            <form onSubmit={registerAgent} className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-3">
              <h2 className="text-sm font-semibold flex items-center gap-2"><KeyRound className="h-4 w-4 text-indigo-400" /> Register New Agent</h2>
              <div className="grid grid-cols-1 md:grid-cols-2 gap-3 text-xs">
                <input required value={hostname} onChange={(e) => setHostname(e.target.value)} placeholder="Hostname (e.g. prod-web-01)" className="rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2" />
                <input value={displayName} onChange={(e) => setDisplayName(e.target.value)} placeholder="Display Name (optional)" className="rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2" />
                <select value={groupId} onChange={(e) => setGroupId(e.target.value)} className="rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2">
                  <option value="">No Group (Ungrouped)</option>
                  {groupsData.groups.map((g) => <option key={g.id} value={g.id}>{g.name}</option>)}
                </select>
                <input required value={publicKey} onChange={(e) => setPublicKey(e.target.value)} placeholder="Ed25519 Base64 Public Key" className="rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2 font-mono-metric" />
              </div>
              <button type="submit" className="rounded bg-indigo-600 px-4 py-1.5 text-xs font-medium text-white hover:bg-indigo-500">Register Agent</button>
            </form>
          )}
        </div>
      )}

      {mode === 'groups' && (
        <div className="space-y-4">
          {canPower && (
            <form onSubmit={createGroup} className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 flex flex-wrap gap-2 items-center text-xs">
              <input required value={groupName} onChange={(e) => setGroupName(e.target.value)} placeholder="New Group Name" className="rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-1.5" />
              <input value={groupTag} onChange={(e) => setGroupTag(e.target.value)} placeholder="Tag (optional)" className="rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-1.5" />
              <button type="submit" className="inline-flex items-center gap-1 rounded bg-indigo-600 px-3 py-1.5 text-white hover:bg-indigo-500">
                <Plus className="h-3.5 w-3.5" /> Create Group
              </button>
            </form>
          )}
          <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 divide-y divide-slate-200 dark:divide-slate-800">
            {groupsData.groups.length === 0 ? (
              <p className="p-4 text-xs text-slate-500">No groups created yet.</p>
            ) : groupsData.groups.map((g) => (
              <div key={g.id} className="flex items-center justify-between p-3 text-xs">
                <div>
                  <span className="font-semibold">{g.name}</span>
                  {g.tag && <span className="ml-2 rounded bg-slate-200 dark:bg-slate-800 px-1.5 py-0.5 text-[10px]">{g.tag}</span>}
                  <span className="ml-2 text-slate-500">({g.servers.length} servers)</span>
                </div>
                {canPower && (
                  <button onClick={() => deleteGroup(g.id)} className="text-rose-400 hover:text-rose-300"><Trash2 className="h-4 w-4" /></button>
                )}
              </div>
            ))}
          </div>
        </div>
      )}

      {mode === 'admin' && userRole === 'Admin' && (
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
          <form onSubmit={saveSmtp} className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-3 text-xs">
            <h2 className="text-sm font-semibold flex items-center gap-2"><Mail className="h-4 w-4 text-sky-400" /> SMTP Configuration</h2>
            <div className="grid grid-cols-2 gap-2">
              <input required value={smtpHost} onChange={(e) => setSmtpHost(e.target.value)} placeholder="SMTP Host" className="rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-1.5" />
              <input type="number" required value={smtpPort} onChange={(e) => setSmtpPort(Number(e.target.value))} placeholder="Port" className="rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-1.5" />
              <input value={smtpUser} onChange={(e) => setSmtpUser(e.target.value)} placeholder="Username (optional)" className="rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-1.5" />
              <input type="password" value={smtpPassword} onChange={(e) => setSmtpPassword(e.target.value)} placeholder="Password (encrypted at rest)" className="rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-1.5" />
              <input required value={smtpFrom} onChange={(e) => setSmtpFrom(e.target.value)} placeholder="From Address" className="col-span-2 rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-1.5" />
            </div>
            <label className="flex items-center gap-2"><input type="checkbox" checked={smtpUseTls} onChange={(e) => setSmtpUseTls(e.target.checked)} /> Use STARTTLS</label>
            <button type="submit" className="rounded bg-indigo-600 px-4 py-1.5 text-white hover:bg-indigo-500">Save SMTP</button>
            <div className="pt-2 border-t border-slate-200 dark:border-slate-800 flex gap-2">
              <input value={testTo} onChange={(e) => setTestTo(e.target.value)} placeholder="Test recipient email" className="flex-1 rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-1.5" />
              <button type="button" onClick={sendTestEmail} className="rounded border border-slate-300 dark:border-slate-700 px-3 py-1.5 hover:bg-slate-100 dark:hover:bg-slate-800">Send Test</button>
            </div>
          </form>

          <form onSubmit={inviteUser} className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-3 text-xs">
            <h2 className="text-sm font-semibold">Invite User</h2>
            <input required type="email" value={inviteEmail} onChange={(e) => setInviteEmail(e.target.value)} placeholder="user@company.com" className="w-full rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-1.5" />
            <select value={inviteRole} onChange={(e) => setInviteRole(e.target.value)} className="w-full rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-1.5">
              <option value="ReadOnly">ReadOnly</option>
              <option value="PowerUser">PowerUser</option>
              <option value="Admin">Admin</option>
            </select>
            <button type="submit" className="rounded bg-indigo-600 px-4 py-1.5 text-white hover:bg-indigo-500">Generate Invite Token</button>
          </form>
        </div>
      )}
    </div>
  );
}
