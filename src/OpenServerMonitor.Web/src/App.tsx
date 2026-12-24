import { useCallback, useEffect, useState } from 'react';
import {
  Activity,
  AlertTriangle,
  ChevronDown,
  ChevronRight,
  Download,
  FolderOpen,
  KeyRound,
  LogOut,
  Moon,
  Search,
  Server,
  ServerCog,
  Settings,
  Sun,
  Users,
} from 'lucide-react';
import { apiFetch, getToken, setToken } from './api';
import { NotificationToggle } from './components/NotificationToggle';
import { ServerDetailView } from './components/ServerDetailView';
import { ServerManagementView } from './components/ServerManagementView';
import { UserManagementView } from './components/UserManagementView';
import { GroupsManagementView } from './components/GroupsManagementView';
import { InstallersView } from './components/InstallersView';
import { SystemSettingsView } from './components/SystemSettingsView';
import { ChangePasswordModal } from './components/ChangePasswordModal';
import type { AlertPayload, AuthUser, GroupsResponse, ServerSummary } from './types';

type ViewMode =
  | { kind: 'server'; id: string }
  | { kind: 'servers' }
  | { kind: 'groups' }
  | { kind: 'installers' }
  | { kind: 'users' }
  | { kind: 'settings' };

const TIME_RANGES = [
  { label: '15m', minutes: 15 },
  { label: '1h', minutes: 60 },
  { label: '6h', minutes: 360 },
  { label: '24h', minutes: 1440 },
  { label: '7d', minutes: 10080 },
];

const VIEW_META: Record<Exclude<ViewMode['kind'], 'server'>, { title: string; subtitle: string }> = {
  servers: { title: 'Server Management', subtitle: 'Register agents, edit thresholds & webhooks, and rotate Ed25519 keys.' },
  groups: { title: 'Group Management', subtitle: 'Organize monitored servers by environment, client, or tag.' },
  installers: { title: 'Agent Downloads', subtitle: 'Download collector installers and copy setup commands.' },
  users: { title: 'Users & Roles', subtitle: 'Manage user accounts, RBAC roles, and pending invitations.' },
  settings: { title: 'System Settings', subtitle: 'Configure outgoing SMTP email alerts and review audit logs.' },
};

export default function App() {
  const [user, setUser] = useState<AuthUser | null>(null);
  const [checkingAuth, setCheckingAuth] = useState(true);
  const [darkMode, setDarkMode] = useState(true);
  const [groupsData, setGroupsData] = useState<GroupsResponse>({ groups: [], ungrouped: [] });
  const [collapsed, setCollapsed] = useState<Record<string, boolean>>({});
  const [search, setSearch] = useState('');
  const [rangeMinutes, setRangeMinutes] = useState(60);
  const [view, setView] = useState<ViewMode>({ kind: 'installers' });
  const [editServerId, setEditServerId] = useState<string | null>(null);
  const [showChangePassword, setShowChangePassword] = useState(false);
  const [recentAlert, setRecentAlert] = useState<AlertPayload | null>(null);
  const [showDisconnectedBanner, setShowDisconnectedBanner] = useState(false);

  // Login / Accept Invite state
  const urlInvite = new URLSearchParams(window.location.search).get('invite') ?? '';
  const [authMode, setAuthMode] = useState<'login' | 'invite'>(urlInvite ? 'invite' : 'login');
  const [email, setEmail] = useState('admin@localhost');
  const [password, setPassword] = useState('');
  const [loginError, setLoginError] = useState('');
  const [loginNotice, setLoginNotice] = useState('');
  const [inviteToken, setInviteToken] = useState(urlInvite);
  const [inviteName, setInviteName] = useState('');
  const [invitePassword, setInvitePassword] = useState('');

  useEffect(() => {
    document.documentElement.classList.toggle('dark', darkMode);
  }, [darkMode]);

  const loadGroups = useCallback(async (): Promise<GroupsResponse | null> => {
    try {
      const data = await apiFetch<GroupsResponse>('/api/v1/groups');
      setGroupsData(data);
      return data;
    } catch {
      return null;
    }
  }, []);

  const pickDefaultView = useCallback((u: AuthUser, data: GroupsResponse | null) => {
    const firstServer = data?.groups.flatMap((g) => g.servers)[0] ?? data?.ungrouped[0];
    if (firstServer) setView({ kind: 'server', id: firstServer.id });
    else if (u.role === 'PowerUser' || u.role === 'Admin') setView({ kind: 'servers' });
    else setView({ kind: 'installers' });
  }, []);

  useEffect(() => {
    if (!getToken()) {
      setCheckingAuth(false);
      return;
    }
    apiFetch<AuthUser>('/api/v1/auth/me')
      .then(async (u) => {
        setUser(u);
        const data = await loadGroups();
        pickDefaultView(u, data);
      })
      .catch(() => setToken(null))
      .finally(() => setCheckingAuth(false));
  }, [loadGroups, pickDefaultView]);

  useEffect(() => {
    if (!user) return;
    const id = window.setInterval(loadGroups, 15_000);
    return () => window.clearInterval(id);
  }, [user, loadGroups]);

  async function handleLogin(e: React.FormEvent) {
    e.preventDefault();
    setLoginError('');
    setLoginNotice('');
    try {
      const res = await apiFetch<{ token: string; user: AuthUser }>('/api/v1/auth/login', {
        method: 'POST',
        body: JSON.stringify({ email, password }),
      });
      setToken(res.token);
      setUser(res.user);
      const data = await loadGroups();
      pickDefaultView(res.user, data);
    } catch (err) {
      setLoginError((err as Error).message || 'Invalid credentials');
    }
  }

  async function handleAcceptInvite(e: React.FormEvent) {
    e.preventDefault();
    setLoginError('');
    setLoginNotice('');
    try {
      await apiFetch('/api/v1/auth/accept-invite', {
        method: 'POST',
        body: JSON.stringify({ token: inviteToken.trim(), displayName: inviteName.trim(), password: invitePassword }),
      });
      setLoginNotice('Account created! You can now sign in.');
      setAuthMode('login');
      setInviteToken('');
      setInviteName('');
      setInvitePassword('');
      window.history.replaceState({}, '', window.location.pathname);
    } catch (err) {
      setLoginError((err as Error).message);
    }
  }

  function handleLogout() {
    setToken(null);
    setUser(null);
    setRecentAlert(null);
  }

  function handleExport() {
    if (view.kind !== 'server') return;
    const to = new Date();
    const from = new Date(to.getTime() - rangeMinutes * 60_000);
    const token = getToken();
    const url = `/api/v1/servers/${view.id}/export?from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}&format=xlsx`;
    fetch(url, { headers: token ? { Authorization: `Bearer ${token}` } : {} })
      .then((r) => r.blob())
      .then((blob) => {
        const a = document.createElement('a');
        a.href = URL.createObjectURL(blob);
        a.download = `server-metrics-${view.id.slice(0, 8)}.xlsx`;
        a.click();
      });
  }

  if (checkingAuth) {
    return <div className="min-h-screen flex items-center justify-center bg-slate-950 text-slate-400 text-sm">Loading OpenServerMonitor...</div>;
  }

  if (!user) {
    return (
      <div className="min-h-screen flex items-center justify-center bg-slate-950 p-4">
        <div className="w-full max-w-sm rounded-xl border border-slate-800 bg-slate-900 p-6 space-y-4">
          <div className="flex items-center gap-2.5">
            <Activity className="h-6 w-6 text-indigo-400" />
            <div>
              <h1 className="text-lg font-semibold text-white">OpenServerMonitor</h1>
              <p className="text-xs text-slate-400">
                {authMode === 'login' ? 'Sign in to view server telemetry' : 'Accept your invitation'}
              </p>
            </div>
          </div>

          {loginNotice && <div className="rounded bg-emerald-500/10 border border-emerald-500/40 p-2 text-xs text-emerald-400">{loginNotice}</div>}
          {loginError && <div className="rounded bg-rose-500/10 border border-rose-500/40 p-2 text-xs text-rose-400">{loginError}</div>}

          {authMode === 'login' ? (
            <form onSubmit={handleLogin} className="space-y-3 text-xs">
              <div>
                <label className="block text-[11px] text-slate-400 mb-1">Email</label>
                <input type="email" required value={email} onChange={(e) => setEmail(e.target.value)} className="w-full rounded-md border border-slate-700 bg-slate-800 px-3 py-2 text-slate-100 focus:outline-none focus:ring-1 focus:ring-indigo-500" />
              </div>
              <div>
                <label className="block text-[11px] text-slate-400 mb-1">Password</label>
                <input type="password" required value={password} onChange={(e) => setPassword(e.target.value)} className="w-full rounded-md border border-slate-700 bg-slate-800 px-3 py-2 text-slate-100 focus:outline-none focus:ring-1 focus:ring-indigo-500" />
              </div>
              <button type="submit" className="w-full rounded-md bg-indigo-600 py-2 font-semibold text-white hover:bg-indigo-500 transition">
                Sign In
              </button>
              <button type="button" onClick={() => { setAuthMode('invite'); setLoginError(''); }} className="w-full text-center text-[11px] text-indigo-400 hover:text-indigo-300 pt-1">
                Have an invite token?
              </button>
            </form>
          ) : (
            <form onSubmit={handleAcceptInvite} className="space-y-3 text-xs">
              <div>
                <label className="block text-[11px] text-slate-400 mb-1">Invite Token</label>
                <input required value={inviteToken} onChange={(e) => setInviteToken(e.target.value)} className="w-full rounded-md border border-slate-700 bg-slate-800 px-3 py-2 font-mono-metric text-slate-100" />
              </div>
              <div>
                <label className="block text-[11px] text-slate-400 mb-1">Display Name</label>
                <input required value={inviteName} onChange={(e) => setInviteName(e.target.value)} placeholder="Jane Doe" className="w-full rounded-md border border-slate-700 bg-slate-800 px-3 py-2 text-slate-100" />
              </div>
              <div>
                <label className="block text-[11px] text-slate-400 mb-1">New Password</label>
                <input type="password" required value={invitePassword} onChange={(e) => setInvitePassword(e.target.value)} className="w-full rounded-md border border-slate-700 bg-slate-800 px-3 py-2 text-slate-100" />
              </div>
              <button type="submit" className="w-full rounded-md bg-indigo-600 py-2 font-semibold text-white hover:bg-indigo-500 transition">
                Create Account
              </button>
              <button type="button" onClick={() => { setAuthMode('login'); setLoginError(''); }} className="w-full text-center text-[11px] text-slate-400 hover:text-slate-200 pt-1">
                Back to Sign In
              </button>
            </form>
          )}
          <div className="pt-2 border-t border-slate-800/80 text-center text-[10px] text-slate-500">
            UI created with Gemini Neon
          </div>
        </div>
      </div>
    );
  }

  const canPower = user.role === 'PowerUser' || user.role === 'Admin';
  const isAdmin = user.role === 'Admin';
  const q = search.trim().toLowerCase();
  const filterServers = (list: ServerSummary[]) =>
    !q ? list : list.filter((s) => s.displayName.toLowerCase().includes(q) || s.hostname.toLowerCase().includes(q));

  const statusDot = (status: string) =>
    status === 'Online' ? 'bg-emerald-500' : status === 'Warning' ? 'bg-amber-500' : status === 'Critical' || status === 'Offline' ? 'bg-rose-500' : 'bg-slate-500';

  const navBtnClass = (active: boolean) =>
    `w-full flex items-center gap-2.5 px-2.5 py-1.5 rounded-md text-xs transition ${
      active
        ? 'bg-indigo-600/15 text-indigo-500 dark:text-indigo-400 font-medium'
        : 'text-slate-600 dark:text-slate-300 hover:bg-slate-100 dark:hover:bg-slate-800'
    }`;

  return (
    <div className="min-h-screen flex bg-slate-50 dark:bg-slate-950 text-slate-900 dark:text-slate-100">
      {/* Left Sidebar */}
      <aside className="w-64 shrink-0 border-r border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 flex flex-col">
        <div className="h-14 px-4 flex items-center gap-2 border-b border-slate-200 dark:border-slate-800">
          <Activity className="h-5 w-5 text-indigo-500" />
          <span className="font-semibold text-sm tracking-tight">OpenServerMonitor</span>
        </div>

        {/* Monitoring Section */}
        <div className="px-3 pt-3 pb-2">
          <div className="text-[10px] font-semibold uppercase tracking-wider text-slate-400 mb-2 px-1">Monitoring</div>
          <div className="relative">
            <Search className="h-3.5 w-3.5 text-slate-400 absolute left-2.5 top-2" />
            <input
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              placeholder="Filter servers..."
              className="w-full rounded-md border border-slate-200 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 pl-8 pr-2.5 py-1.5 text-xs focus:outline-none focus:ring-1 focus:ring-indigo-500"
            />
          </div>
        </div>

        <div className="flex-1 overflow-y-auto px-2 pb-4 space-y-2 text-xs">
          {groupsData.groups.map((g) => {
            const items = filterServers(g.servers);
            const isCollapsed = collapsed[g.id];
            return (
              <div key={g.id}>
                <button
                  onClick={() => setCollapsed((prev) => ({ ...prev, [g.id]: !prev[g.id] }))}
                  className="w-full flex items-center justify-between px-2 py-1.5 rounded hover:bg-slate-100 dark:hover:bg-slate-800 font-medium text-slate-600 dark:text-slate-300"
                >
                  <span className="flex items-center gap-1.5 truncate">
                    {isCollapsed ? <ChevronRight className="h-3.5 w-3.5" /> : <ChevronDown className="h-3.5 w-3.5" />}
                    <span className="truncate">{g.name}</span>
                  </span>
                  <span className="font-mono-metric text-[10px] rounded bg-slate-200 dark:bg-slate-800 px-1.5">{items.length}</span>
                </button>
                {!isCollapsed && (
                  <div className="mt-0.5 space-y-0.5 pl-4">
                    {items.map((s) => (
                      <button
                        key={s.id}
                        onClick={() => setView({ kind: 'server', id: s.id })}
                        className={`w-full flex items-center justify-between px-2 py-1.5 rounded text-left transition ${
                          view.kind === 'server' && view.id === s.id
                            ? 'bg-indigo-600/15 text-indigo-500 dark:text-indigo-400 font-medium'
                            : 'hover:bg-slate-100 dark:hover:bg-slate-800/70'
                        }`}
                      >
                        <span className="flex items-center gap-2 truncate">
                          <span className={`h-2 w-2 rounded-full shrink-0 ${statusDot(s.status)}`} />
                          <span className="truncate">{s.displayName}</span>
                        </span>
                        <span className="text-[10px] text-slate-400 uppercase">{s.osType === 'Windows' ? 'WIN' : 'LNX'}</span>
                      </button>
                    ))}
                  </div>
                )}
              </div>
            );
          })}

          {filterServers(groupsData.ungrouped).length > 0 && (
            <div>
              <div className="px-2 py-1 text-[11px] font-medium uppercase tracking-wider text-slate-400">Ungrouped</div>
              <div className="space-y-0.5 pl-2">
                {filterServers(groupsData.ungrouped).map((s) => (
                  <button
                    key={s.id}
                    onClick={() => setView({ kind: 'server', id: s.id })}
                    className={`w-full flex items-center justify-between px-2 py-1.5 rounded text-left transition ${
                      view.kind === 'server' && view.id === s.id
                        ? 'bg-indigo-600/15 text-indigo-500 dark:text-indigo-400 font-medium'
                        : 'hover:bg-slate-100 dark:hover:bg-slate-800/70'
                    }`}
                  >
                    <span className="flex items-center gap-2 truncate">
                      <span className={`h-2 w-2 rounded-full shrink-0 ${statusDot(s.status)}`} />
                      <span className="truncate">{s.displayName}</span>
                    </span>
                    <Server className="h-3 w-3 text-slate-400 shrink-0" />
                  </button>
                ))}
              </div>
            </div>
          )}
        </div>

        {/* Management Section */}
        <div className="border-t border-slate-200 dark:border-slate-800 p-2.5 space-y-1">
          <div className="text-[10px] font-semibold uppercase tracking-wider text-slate-400 px-2 pb-1">Management</div>
          {canPower && (
            <button onClick={() => setView({ kind: 'servers' })} className={navBtnClass(view.kind === 'servers')}>
              <ServerCog className="h-3.5 w-3.5" /> Servers
            </button>
          )}
          {canPower && (
            <button onClick={() => setView({ kind: 'groups' })} className={navBtnClass(view.kind === 'groups')}>
              <FolderOpen className="h-3.5 w-3.5" /> Groups
            </button>
          )}
          <button onClick={() => setView({ kind: 'installers' })} className={navBtnClass(view.kind === 'installers')}>
            <Download className="h-3.5 w-3.5" /> Agent Downloads
          </button>
          {isAdmin && (
            <button onClick={() => setView({ kind: 'users' })} className={navBtnClass(view.kind === 'users')}>
              <Users className="h-3.5 w-3.5" /> Users & Roles
            </button>
          )}
          {isAdmin && (
            <button onClick={() => setView({ kind: 'settings' })} className={navBtnClass(view.kind === 'settings')}>
              <Settings className="h-3.5 w-3.5" /> System Settings
            </button>
          )}
        </div>
      </aside>

      {/* Main Area */}
      <div className="flex-1 flex flex-col min-w-0">
        {showDisconnectedBanner && (
          <div className="bg-amber-500/15 border-b border-amber-500/40 px-4 py-2 text-xs text-amber-400 flex items-center gap-2">
            <AlertTriangle className="h-4 w-4 shrink-0" />
            <span>Live alert notifications have been disconnected for 30 minutes. Please toggle notifications ON again to resume real-time alerts.</span>
          </div>
        )}

        {/* Context-Aware Top Bar */}
        <header className="h-14 border-b border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 px-4 flex items-center justify-between gap-3">
          {view.kind === 'server' ? (
            <div className="flex items-center gap-1">
              {TIME_RANGES.map((r) => (
                <button
                  key={r.label}
                  onClick={() => setRangeMinutes(r.minutes)}
                  className={`rounded px-2 py-1 text-xs font-mono-metric transition ${
                    rangeMinutes === r.minutes ? 'bg-indigo-600 text-white' : 'text-slate-500 hover:bg-slate-100 dark:hover:bg-slate-800'
                  }`}
                >
                  {r.label}
                </button>
              ))}
            </div>
          ) : (
            <div className="min-w-0">
              <h1 className="text-sm font-semibold truncate">{VIEW_META[view.kind].title}</h1>
              <p className="text-[11px] text-slate-500 truncate hidden md:block">{VIEW_META[view.kind].subtitle}</p>
            </div>
          )}

          <div className="flex items-center gap-2 shrink-0">
            {view.kind === 'server' && (
              <button onClick={handleExport} className="inline-flex items-center gap-1.5 rounded-md border border-slate-300 dark:border-slate-700 px-2.5 py-1.5 text-xs hover:bg-slate-100 dark:hover:bg-slate-800">
                <Download className="h-3.5 w-3.5" /> Export .xlsx
              </button>
            )}
            <NotificationToggle
              onAlert={(a) => setRecentAlert(a)}
              onDisconnectedBanner={(s) => setShowDisconnectedBanner(s)}
            />
            <button onClick={() => setDarkMode((d) => !d)} className="rounded-md border border-slate-300 dark:border-slate-700 p-1.5 hover:bg-slate-100 dark:hover:bg-slate-800" title="Toggle theme">
              {darkMode ? <Sun className="h-3.5 w-3.5" /> : <Moon className="h-3.5 w-3.5" />}
            </button>
            <div className="hidden sm:flex items-center gap-2 pl-2 border-l border-slate-200 dark:border-slate-800 text-xs">
              <span className="rounded bg-indigo-500/15 px-1.5 py-0.5 text-[10px] font-medium text-indigo-400">{user.role}</span>
              <span className="text-slate-500 truncate max-w-[140px]">{user.email}</span>
              <button onClick={() => setShowChangePassword(true)} title="Change Password" className="text-slate-400 hover:text-indigo-400">
                <KeyRound className="h-3.5 w-3.5" />
              </button>
              <button onClick={handleLogout} title="Logout" className="text-slate-400 hover:text-rose-400">
                <LogOut className="h-4 w-4" />
              </button>
            </div>
          </div>
        </header>

        <main className="flex-1 p-5 overflow-y-auto">
          {recentAlert && (
            <div className="mb-4 rounded-lg border border-rose-500/40 bg-rose-500/10 p-3 text-xs flex items-center justify-between">
              <span><strong>{recentAlert.title}</strong> — {recentAlert.message}</span>
              <button onClick={() => setRecentAlert(null)} className="text-rose-300 hover:text-white ml-4">Dismiss</button>
            </div>
          )}

          {view.kind === 'server' && (
            <ServerDetailView
              serverId={view.id}
              rangeMinutes={rangeMinutes}
              userRole={user.role}
              darkMode={darkMode}
              onManageServer={(id) => {
                setEditServerId(id);
                setView({ kind: 'servers' });
              }}
            />
          )}
          {view.kind === 'servers' && canPower && (
            <ServerManagementView
              groupsData={groupsData}
              onRefreshGroups={loadGroups}
              onOpenTelemetry={(id) => setView({ kind: 'server', id })}
              initialEditServerId={editServerId}
              onClearInitialEdit={() => setEditServerId(null)}
            />
          )}
          {view.kind === 'groups' && canPower && (
            <GroupsManagementView groupsData={groupsData} onRefreshGroups={loadGroups} />
          )}
          {view.kind === 'installers' && <InstallersView />}
          {view.kind === 'users' && isAdmin && <UserManagementView currentUser={user} />}
          {view.kind === 'settings' && isAdmin && <SystemSettingsView />}
        </main>

        <footer className="px-5 py-2 border-t border-slate-200 dark:border-slate-800/80 text-[11px] text-slate-400 dark:text-slate-500 flex items-center justify-between">
          <span>OpenServerMonitor</span>
          <span>UI created with Gemini Neon</span>
        </footer>
      </div>

      {showChangePassword && <ChangePasswordModal onClose={() => setShowChangePassword(false)} />}
    </div>
  );
}
