import { useCallback, useEffect, useState } from 'react';
import { Check, Copy, MailPlus, Trash2, UserCheck, UserX, X } from 'lucide-react';
import { apiFetch } from '../api';
import type { AuthUser, ManagedUser, PendingInvite, UserRole } from '../types';

interface UserManagementViewProps {
  currentUser: AuthUser;
}

const ROLE_HINTS: Record<UserRole, string> = {
  ReadOnly: 'View groups, servers, metrics, graphs, and export .xlsx.',
  PowerUser: 'ReadOnly + register/edit servers, rotate keys, manage groups & excluded disks.',
  Admin: 'Full access including SMTP settings, user invites, roles, and audit logs.',
};

export function UserManagementView({ currentUser }: UserManagementViewProps) {
  const [users, setUsers] = useState<ManagedUser[]>([]);
  const [invites, setInvites] = useState<PendingInvite[]>([]);
  const [loading, setLoading] = useState(true);
  const [banner, setBanner] = useState<{ kind: 'ok' | 'err'; text: string } | null>(null);

  const [inviteEmail, setInviteEmail] = useState('');
  const [inviteRole, setInviteRole] = useState<UserRole>('ReadOnly');
  const [inviteBusy, setInviteBusy] = useState(false);
  const [generatedInviteUrl, setGeneratedInviteUrl] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);

  const loadAll = useCallback(async () => {
    setLoading(true);
    try {
      const [u, inv] = await Promise.all([
        apiFetch<ManagedUser[]>('/api/v1/admin/users'),
        apiFetch<PendingInvite[]>('/api/v1/admin/invites'),
      ]);
      setUsers(u);
      setInvites(inv);
    } catch (err) {
      setBanner({ kind: 'err', text: (err as Error).message });
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    loadAll();
  }, [loadAll]);

  async function handleRoleChange(user: ManagedUser, role: UserRole) {
    setBanner(null);
    try {
      await apiFetch(`/api/v1/admin/users/${user.id}/role`, {
        method: 'PUT',
        body: JSON.stringify({ role }),
      });
      setUsers((prev) => prev.map((u) => (u.id === user.id ? { ...u, role } : u)));
      setBanner({ kind: 'ok', text: `Updated ${user.email} role to ${role}.` });
    } catch (err) {
      setBanner({ kind: 'err', text: (err as Error).message });
    }
  }

  async function handleToggleStatus(user: ManagedUser) {
    setBanner(null);
    const next = !user.isActive;
    try {
      await apiFetch(`/api/v1/admin/users/${user.id}/status`, {
        method: 'PUT',
        body: JSON.stringify({ isActive: next }),
      });
      setUsers((prev) => prev.map((u) => (u.id === user.id ? { ...u, isActive: next } : u)));
      setBanner({ kind: 'ok', text: `${next ? 'Activated' : 'Deactivated'} ${user.email}.` });
    } catch (err) {
      setBanner({ kind: 'err', text: (err as Error).message });
    }
  }

  async function handleInvite(e: React.FormEvent) {
    e.preventDefault();
    setInviteBusy(true);
    setBanner(null);
    setGeneratedInviteUrl(null);
    try {
      const res = await apiFetch<{ token: string; email: string }>('/api/v1/admin/users/invite', {
        method: 'POST',
        body: JSON.stringify({ email: inviteEmail.trim(), role: inviteRole }),
      });
      const url = `${window.location.origin}/?invite=${encodeURIComponent(res.token)}`;
      setGeneratedInviteUrl(url);
      setInviteEmail('');
      await loadAll();
    } catch (err) {
      setBanner({ kind: 'err', text: (err as Error).message });
    } finally {
      setInviteBusy(false);
    }
  }

  async function handleRevokeInvite(invite: PendingInvite) {
    if (!window.confirm(`Revoke pending invite for ${invite.email}?`)) return;
    try {
      await apiFetch(`/api/v1/admin/invites/${invite.id}`, { method: 'DELETE' });
      setBanner({ kind: 'ok', text: `Revoked invite for ${invite.email}.` });
      await loadAll();
    } catch (err) {
      setBanner({ kind: 'err', text: (err as Error).message });
    }
  }

  const activeCount = users.filter((u) => u.isActive).length;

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

      {/* Summary Cards */}
      <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
        {[
          ['Total Users', users.length],
          ['Active Users', activeCount],
          ['Pending Invites', invites.length],
        ].map(([label, val]) => (
          <div key={String(label)} className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4">
            <div className="text-[11px] uppercase tracking-wider text-slate-500">{label}</div>
            <div className="font-mono-metric text-2xl font-semibold mt-1">{val}</div>
          </div>
        ))}
      </div>

      <div className="grid grid-cols-1 xl:grid-cols-3 gap-4">
        {/* Users Table */}
        <div className="xl:col-span-2 rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 overflow-hidden">
          <div className="border-b border-slate-200 dark:border-slate-800 px-4 py-3">
            <h3 className="text-sm font-semibold">Users & Permissions</h3>
          </div>
          <div className="overflow-x-auto">
            <table className="w-full text-left text-xs">
              <thead className="border-b border-slate-200 dark:border-slate-800 bg-slate-50 dark:bg-slate-950/60 text-[11px] uppercase text-slate-500">
                <tr>
                  <th className="py-2.5 px-4">User</th>
                  <th className="py-2.5 px-3">Role</th>
                  <th className="py-2.5 px-3">Status</th>
                  <th className="py-2.5 px-3">Last Login</th>
                  <th className="py-2.5 px-4 text-right">Action</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100 dark:divide-slate-800/70">
                {loading ? (
                  <tr><td colSpan={5} className="p-6 text-center text-slate-500">Loading users...</td></tr>
                ) : users.map((u) => {
                  const isSelf = u.id === currentUser.id;
                  return (
                    <tr key={u.id} className="hover:bg-slate-50 dark:hover:bg-slate-800/40">
                      <td className="py-3 px-4">
                        <div className="font-medium flex items-center gap-1.5">
                          {u.displayName}
                          {isSelf && <span className="rounded bg-indigo-500/15 px-1.5 py-0.5 text-[10px] text-indigo-400">You</span>}
                        </div>
                        <div className="font-mono-metric text-[11px] text-slate-500">{u.email}</div>
                      </td>
                      <td className="py-3 px-3">
                        <select
                          value={u.role}
                          onChange={(e) => handleRoleChange(u, e.target.value as UserRole)}
                          className="rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-2 py-1 text-xs"
                        >
                          <option value="ReadOnly">ReadOnly</option>
                          <option value="PowerUser">PowerUser</option>
                          <option value="Admin">Admin</option>
                        </select>
                      </td>
                      <td className="py-3 px-3">
                        <span
                          className={`inline-flex rounded-full border px-2 py-0.5 text-[11px] font-medium ${
                            u.isActive
                              ? 'bg-emerald-500/15 text-emerald-400 border-emerald-500/30'
                              : 'bg-slate-700/40 text-slate-400 border-slate-600'
                          }`}
                        >
                          {u.isActive ? 'Active' : 'Disabled'}
                        </span>
                      </td>
                      <td className="py-3 px-3 font-mono-metric text-[11px] text-slate-500">
                        {u.lastLoginAtUtc ? new Date(u.lastLoginAtUtc).toLocaleString() : 'Never'}
                      </td>
                      <td className="py-3 px-4 text-right">
                        <button
                          disabled={isSelf}
                          onClick={() => handleToggleStatus(u)}
                          title={isSelf ? 'Cannot deactivate your own account' : u.isActive ? 'Deactivate User' : 'Activate User'}
                          className="inline-flex items-center gap-1 rounded border border-slate-300 dark:border-slate-700 px-2 py-1 text-[11px] hover:bg-slate-100 dark:hover:bg-slate-800 disabled:opacity-40"
                        >
                          {u.isActive ? <><UserX className="h-3 w-3 text-rose-400" /> Disable</> : <><UserCheck className="h-3 w-3 text-emerald-400" /> Enable</>}
                        </button>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </div>

        {/* Invite User Card */}
        <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-4">
          <h3 className="text-sm font-semibold flex items-center gap-2">
            <MailPlus className="h-4 w-4 text-indigo-400" /> Invite New User
          </h3>
          <form onSubmit={handleInvite} className="space-y-3 text-xs">
            <div>
              <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">Email Address *</label>
              <input
                type="email"
                required
                value={inviteEmail}
                onChange={(e) => setInviteEmail(e.target.value)}
                placeholder="teammate@company.com"
                className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2"
              />
            </div>
            <div>
              <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">Role</label>
              <select
                value={inviteRole}
                onChange={(e) => setInviteRole(e.target.value as UserRole)}
                className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2"
              >
                <option value="ReadOnly">ReadOnly</option>
                <option value="PowerUser">PowerUser</option>
                <option value="Admin">Admin</option>
              </select>
              <p className="mt-1.5 text-[11px] text-slate-500">{ROLE_HINTS[inviteRole]}</p>
            </div>
            <button
              type="submit"
              disabled={inviteBusy}
              className="w-full rounded-md bg-indigo-600 py-2 font-medium text-white hover:bg-indigo-500 disabled:opacity-60"
            >
              {inviteBusy ? 'Generating Invite...' : 'Generate Invite Link'}
            </button>
          </form>

          {generatedInviteUrl && (
            <div className="rounded-lg border border-emerald-500/40 bg-emerald-500/10 p-3 space-y-2 text-xs">
              <div className="font-medium text-emerald-400">Share this one-time invite link:</div>
              <div className="flex gap-2">
                <input readOnly value={generatedInviteUrl} className="flex-1 rounded border border-emerald-500/30 bg-slate-950 px-2 py-1.5 font-mono-metric text-[11px] text-slate-200" />
                <button
                  onClick={() => {
                    navigator.clipboard.writeText(generatedInviteUrl).catch(() => {});
                    setCopied(true);
                    window.setTimeout(() => setCopied(false), 1500);
                  }}
                  className="rounded border border-emerald-500/40 px-2.5 py-1.5 text-emerald-300 hover:bg-emerald-500/20"
                >
                  {copied ? <Check className="h-3.5 w-3.5" /> : <Copy className="h-3.5 w-3.5" />}
                </button>
              </div>
            </div>
          )}
        </div>
      </div>

      {/* Pending Invites */}
      {invites.length > 0 && (
        <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 overflow-hidden">
          <div className="border-b border-slate-200 dark:border-slate-800 px-4 py-3">
            <h3 className="text-sm font-semibold">Pending Invites</h3>
          </div>
          <div className="overflow-x-auto">
            <table className="w-full text-left text-xs">
              <thead className="border-b border-slate-200 dark:border-slate-800 bg-slate-50 dark:bg-slate-950/60 text-[11px] uppercase text-slate-500">
                <tr>
                  <th className="py-2.5 px-4">Email</th>
                  <th className="py-2.5 px-3">Role</th>
                  <th className="py-2.5 px-3">Expires</th>
                  <th className="py-2.5 px-4 text-right">Action</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100 dark:divide-slate-800/70">
                {invites.map((inv) => (
                  <tr key={inv.id}>
                    <td className="py-2.5 px-4 font-mono-metric">{inv.email}</td>
                    <td className="py-2.5 px-3">{inv.role}</td>
                    <td className="py-2.5 px-3 font-mono-metric text-[11px] text-slate-500">
                      {new Date(inv.expiresAtUtc).toLocaleString()}
                    </td>
                    <td className="py-2.5 px-4 text-right">
                      <button onClick={() => handleRevokeInvite(inv)} className="inline-flex items-center gap-1 text-rose-400 hover:text-rose-300 text-[11px]">
                        <Trash2 className="h-3.5 w-3.5" /> Revoke
                      </button>
                    </td>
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
