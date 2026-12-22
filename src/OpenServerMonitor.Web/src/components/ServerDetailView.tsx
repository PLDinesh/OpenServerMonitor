import { useEffect, useMemo, useState } from 'react';
import { Cpu, MemoryStick, ListTree, Users, HardDrive, Network, Ban, Settings2, ScrollText } from 'lucide-react';
import { apiFetch } from '../api';
import { EChartBox } from './EChartBox';
import { SystemLogsTab } from './SystemLogsTab';
import {
  formatBytes,
  type CpuMetric,
  type DiskMetric,
  type MemoryMetric,
  type NetworkMetric,
  type ProcessMetric,
  type ServerDetail,
  type SessionMetric,
  type UserRole,
} from '../types';

type TabKey = 'cpu' | 'memory' | 'processes' | 'sessions' | 'disks' | 'network' | 'logs';

interface ServerDetailViewProps {
  serverId: string;
  rangeMinutes: number;
  userRole: UserRole;
  darkMode: boolean;
  onManageServer?: (id: string) => void;
}

export function ServerDetailView({ serverId, rangeMinutes, userRole, darkMode, onManageServer }: ServerDetailViewProps) {
  const [tab, setTab] = useState<TabKey>('cpu');
  const [detail, setDetail] = useState<ServerDetail | null>(null);
  const [cpu, setCpu] = useState<CpuMetric[]>([]);
  const [memory, setMemory] = useState<MemoryMetric[]>([]);
  const [disks, setDisks] = useState<DiskMetric[]>([]);
  const [processes, setProcesses] = useState<ProcessMetric[]>([]);
  const [sessions, setSessions] = useState<SessionMetric[]>([]);
  const [network, setNetwork] = useState<NetworkMetric[]>([]);
  const [procQuery, setProcQuery] = useState('');
  const [procSort, setProcSort] = useState<'cpuPercent' | 'workingSetBytes' | 'privateBytes'>('cpuPercent');
  const canEdit = userRole === 'PowerUser' || userRole === 'Admin';

  useEffect(() => {
    let active = true;
    const to = new Date();
    const from = new Date(to.getTime() - rangeMinutes * 60_000);
    const qs = `from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}`;

    async function load() {
      try {
        const [d, c, m, dk, pr, ss, nw] = await Promise.all([
          apiFetch<ServerDetail>(`/api/v1/servers/${serverId}`),
          apiFetch<CpuMetric[]>(`/api/v1/servers/${serverId}/metrics/cpu?${qs}`),
          apiFetch<MemoryMetric[]>(`/api/v1/servers/${serverId}/metrics/memory?${qs}`),
          apiFetch<DiskMetric[]>(`/api/v1/servers/${serverId}/metrics/disks?${qs}`),
          apiFetch<ProcessMetric[]>(`/api/v1/servers/${serverId}/metrics/processes?${qs}`),
          apiFetch<SessionMetric[]>(`/api/v1/servers/${serverId}/metrics/sessions?${qs}`),
          apiFetch<NetworkMetric[]>(`/api/v1/servers/${serverId}/metrics/network?${qs}`),
        ]);
        if (!active) return;
        setDetail(d);
        setCpu(c);
        setMemory(m);
        setDisks(dk);
        setProcesses(pr);
        setSessions(ss);
        setNetwork(nw);
      } catch {
        // transient fetch error
      }
    }

    load();
    const id = window.setInterval(load, 15_000);
    return () => {
      active = false;
      window.clearInterval(id);
    };
  }, [serverId, rangeMinutes]);

  async function toggleExcludeDisk(mountPoint: string) {
    if (!detail || !canEdit) return;
    const current = detail.excludedDisks ?? [];
    const exists = current.some((x) => x.toLowerCase() === mountPoint.toLowerCase());
    const next = exists ? current.filter((x) => x.toLowerCase() !== mountPoint.toLowerCase()) : [...current, mountPoint];
    await apiFetch(`/api/v1/servers/${detail.id}`, {
      method: 'PUT',
      body: JSON.stringify({ excludedDisks: next }),
    });
    setDetail({ ...detail, excludedDisks: next });
  }

  const axisColor = darkMode ? '#94a3b8' : '#475569';
  const gridColor = darkMode ? '#1e293b' : '#e2e8f0';

  const latestCpu = cpu[cpu.length - 1];
  const latestMem = memory[memory.length - 1];
  const latestPerCore: number[] = useMemo(() => {
    try { return latestCpu ? JSON.parse(latestCpu.perCorePercentJson) : []; } catch { return []; }
  }, [latestCpu]);

  const latestDisks = useMemo(() => {
    const map = new Map<string, DiskMetric>();
    for (const d of disks) {
      if (!map.has(d.mountPoint)) map.set(d.mountPoint, d);
    }
    return Array.from(map.values());
  }, [disks]);

  const filteredProcs = useMemo(() => {
    const q = procQuery.trim().toLowerCase();
    return processes
      .filter((p) => !q || p.name.toLowerCase().includes(q) || String(p.pid).includes(q) || p.username.toLowerCase().includes(q))
      .sort((a, b) => b[procSort] - a[procSort]);
  }, [processes, procQuery, procSort]);

  const tabs: { key: TabKey; label: string; icon: React.ReactNode }[] = [
    { key: 'cpu', label: 'CPU', icon: <Cpu className="h-3.5 w-3.5" /> },
    { key: 'memory', label: 'Memory', icon: <MemoryStick className="h-3.5 w-3.5" /> },
    { key: 'processes', label: `Processes (${processes.length})`, icon: <ListTree className="h-3.5 w-3.5" /> },
    { key: 'sessions', label: `Sessions (${sessions.length})`, icon: <Users className="h-3.5 w-3.5" /> },
    { key: 'disks', label: `Disks (${latestDisks.length})`, icon: <HardDrive className="h-3.5 w-3.5" /> },
    { key: 'network', label: 'Network', icon: <Network className="h-3.5 w-3.5" /> },
    { key: 'logs', label: 'System Logs', icon: <ScrollText className="h-3.5 w-3.5" /> },
  ];

  const statusBadge =
    detail?.status === 'Online'
      ? 'bg-emerald-500/15 text-emerald-400 border-emerald-500/30'
      : detail?.status === 'Warning'
        ? 'bg-amber-500/15 text-amber-400 border-amber-500/30'
        : detail?.status === 'Critical' || detail?.status === 'Offline'
          ? 'bg-rose-500/15 text-rose-400 border-rose-500/30'
          : 'bg-slate-700/50 text-slate-300 border-slate-600';

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4">
        <div>
          <div className="flex items-center gap-2.5">
            <h2 className="text-lg font-semibold">{detail?.displayName ?? 'Loading...'}</h2>
            <span className={`inline-flex items-center rounded-full border px-2 py-0.5 text-[11px] font-medium ${statusBadge}`}>
              {detail?.status ?? 'Pending'}
            </span>
            {detail?.isAws && (
              <span className="rounded bg-amber-500/15 px-1.5 py-0.5 text-[10px] font-semibold text-amber-400">
                AWS {detail.awsRegion}
              </span>
            )}
          </div>
          <p className="font-mono-metric text-xs text-slate-500 dark:text-slate-400 mt-0.5">
            {detail?.hostname} · {detail?.osType} {detail?.osVersion} · {detail?.architecture}
          </p>
        </div>
        <div className="flex items-center gap-4 font-mono-metric text-xs">
          <div>
            <span className="text-slate-500 dark:text-slate-400">CPU </span>
            <span className="font-semibold text-sky-400">{latestCpu ? `${latestCpu.totalPercent.toFixed(1)}%` : '—'}</span>
          </div>
          <div>
            <span className="text-slate-500 dark:text-slate-400">RAM </span>
            <span className="font-semibold text-indigo-400">{latestMem ? `${latestMem.usedPercent.toFixed(1)}%` : '—'}</span>
          </div>
          {canEdit && onManageServer && (
            <button
              onClick={() => onManageServer(serverId)}
              className="font-sans inline-flex items-center gap-1.5 rounded-md border border-slate-300 dark:border-slate-700 px-2.5 py-1.5 text-xs hover:bg-slate-100 dark:hover:bg-slate-800"
            >
              <Settings2 className="h-3.5 w-3.5" /> Configure
            </button>
          )}
        </div>
      </div>

      {/* Tabs */}
      <div className="flex flex-wrap gap-1 border-b border-slate-200 dark:border-slate-800">
        {tabs.map((t) => (
          <button
            key={t.key}
            onClick={() => setTab(t.key)}
            className={`inline-flex items-center gap-1.5 px-3 py-2 text-xs font-medium border-b-2 transition ${
              tab === t.key
                ? 'border-indigo-500 text-indigo-500 dark:text-indigo-400'
                : 'border-transparent text-slate-500 hover:text-slate-900 dark:hover:text-slate-200'
            }`}
          >
            {t.icon}
            {t.label}
          </button>
        ))}
      </div>

      {/* Tab Content */}
      {tab === 'cpu' && (
        <div className="space-y-4">
          <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4">
            <h3 className="text-xs font-semibold uppercase tracking-wider text-slate-500 dark:text-slate-400 mb-2">
              Total CPU Usage (%)
            </h3>
            <EChartBox
              height={260}
              option={{
                tooltip: { trigger: 'axis' },
                grid: { left: 42, right: 16, top: 16, bottom: 28 },
                xAxis: {
                  type: 'category',
                  data: cpu.map((c) => new Date(c.recordedAtUtc).toLocaleTimeString()),
                  axisLabel: { color: axisColor, fontSize: 10 },
                },
                yAxis: {
                  type: 'value',
                  min: 0,
                  max: 100,
                  axisLabel: { color: axisColor, fontSize: 10, formatter: '{value}%' },
                  splitLine: { lineStyle: { color: gridColor } },
                },
                series: [
                  {
                    name: 'Total %',
                    type: 'line',
                    smooth: true,
                    showSymbol: false,
                    data: cpu.map((c) => c.totalPercent),
                    lineStyle: { color: '#0ea5e9', width: 2 },
                    areaStyle: { color: 'rgba(14,165,233,0.18)' },
                  },
                  {
                    name: 'User %',
                    type: 'line',
                    smooth: true,
                    showSymbol: false,
                    data: cpu.map((c) => c.userPercent),
                    lineStyle: { color: '#10b981', width: 1.5 },
                  },
                  {
                    name: 'Sys %',
                    type: 'line',
                    smooth: true,
                    showSymbol: false,
                    data: cpu.map((c) => c.systemPercent),
                    lineStyle: { color: '#f59e0b', width: 1.5 },
                  },
                ],
              }}
            />
          </div>

          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4">
              <h3 className="text-xs font-semibold uppercase tracking-wider text-slate-500 dark:text-slate-400 mb-3">
                Per-Core Utilization ({latestCpu?.coreCount ?? 0} Cores)
              </h3>
              <div className="grid grid-cols-2 sm:grid-cols-4 gap-2">
                {latestPerCore.map((val, idx) => (
                  <div key={idx} className="rounded bg-slate-100 dark:bg-slate-800/80 p-2">
                    <div className="flex justify-between font-mono-metric text-[11px] mb-1">
                      <span className="text-slate-500">C{idx}</span>
                      <span>{val.toFixed(0)}%</span>
                    </div>
                    <div className="h-1.5 rounded bg-slate-300 dark:bg-slate-700 overflow-hidden">
                      <div
                        className={`h-full ${val > 85 ? 'bg-rose-500' : val > 60 ? 'bg-amber-500' : 'bg-emerald-500'}`}
                        style={{ width: `${Math.min(100, val)}%` }}
                      />
                    </div>
                  </div>
                ))}
              </div>
            </div>

            <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 font-mono-metric text-xs space-y-2">
              <h3 className="font-sans text-xs font-semibold uppercase tracking-wider text-slate-500 dark:text-slate-400 mb-2">
                CPU Breakdown & Load
              </h3>
              <div className="flex justify-between"><span>User</span><span>{latestCpu?.userPercent.toFixed(2) ?? '—'}%</span></div>
              <div className="flex justify-between"><span>System</span><span>{latestCpu?.systemPercent.toFixed(2) ?? '—'}%</span></div>
              <div className="flex justify-between"><span>IO Wait</span><span>{latestCpu?.ioWaitPercent.toFixed(2) ?? '—'}%</span></div>
              <div className="flex justify-between"><span>Idle</span><span>{latestCpu?.idlePercent.toFixed(2) ?? '—'}%</span></div>
              <div className="flex justify-between pt-2 border-t border-slate-200 dark:border-slate-800">
                <span>Load Avg (1/5/15m)</span>
                <span>
                  {latestCpu?.loadAverage1m != null
                    ? `${latestCpu.loadAverage1m.toFixed(2)} / ${latestCpu.loadAverage5m?.toFixed(2)} / ${latestCpu.loadAverage15m?.toFixed(2)}`
                    : 'N/A'}
                </span>
              </div>
            </div>
          </div>
        </div>
      )}

      {tab === 'memory' && (
        <div className="space-y-4">
          <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4">
            <h3 className="text-xs font-semibold uppercase tracking-wider text-slate-500 dark:text-slate-400 mb-2">
              RAM & Swap Usage (%)
            </h3>
            <EChartBox
              height={260}
              option={{
                tooltip: { trigger: 'axis' },
                grid: { left: 42, right: 16, top: 16, bottom: 28 },
                xAxis: {
                  type: 'category',
                  data: memory.map((m) => new Date(m.recordedAtUtc).toLocaleTimeString()),
                  axisLabel: { color: axisColor, fontSize: 10 },
                },
                yAxis: {
                  type: 'value',
                  min: 0,
                  max: 100,
                  axisLabel: { color: axisColor, fontSize: 10, formatter: '{value}%' },
                  splitLine: { lineStyle: { color: gridColor } },
                },
                series: [
                  {
                    name: 'RAM %',
                    type: 'line',
                    smooth: true,
                    showSymbol: false,
                    data: memory.map((m) => m.usedPercent),
                    lineStyle: { color: '#4f46e5', width: 2 },
                    areaStyle: { color: 'rgba(79,70,229,0.2)' },
                  },
                  {
                    name: 'Swap %',
                    type: 'line',
                    smooth: true,
                    showSymbol: false,
                    data: memory.map((m) => m.swapUsedPercent),
                    lineStyle: { color: '#f59e0b', width: 1.5 },
                  },
                ],
              }}
            />
          </div>

          <div className="grid grid-cols-2 sm:grid-cols-4 gap-3 font-mono-metric text-xs">
            {[
              ['Total RAM', latestMem ? formatBytes(latestMem.totalBytes) : '—'],
              ['Used RAM', latestMem ? formatBytes(latestMem.usedBytes) : '—'],
              ['Available', latestMem ? formatBytes(latestMem.availableBytes) : '—'],
              ['Cached', latestMem ? formatBytes(latestMem.cachedBytes) : '—'],
              ['Swap Total', latestMem ? formatBytes(latestMem.swapTotalBytes) : '—'],
              ['Swap Used', latestMem ? formatBytes(latestMem.swapUsedBytes) : '—'],
            ].map(([label, val]) => (
              <div key={label} className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-3">
                <div className="font-sans text-[11px] text-slate-500">{label}</div>
                <div className="text-sm font-semibold mt-1">{val}</div>
              </div>
            ))}
          </div>
        </div>
      )}

      {tab === 'processes' && (
        <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-3">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <input
              value={procQuery}
              onChange={(e) => setProcQuery(e.target.value)}
              placeholder="Filter by PID, name, or user..."
              className="w-64 rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-1.5 text-xs focus:outline-none focus:ring-1 focus:ring-indigo-500"
            />
            <div className="flex gap-1 text-xs">
              {(['cpuPercent', 'workingSetBytes', 'privateBytes'] as const).map((k) => (
                <button
                  key={k}
                  onClick={() => setProcSort(k)}
                  className={`rounded px-2 py-1 border ${
                    procSort === k ? 'border-indigo-500 bg-indigo-500/10 text-indigo-400' : 'border-slate-300 dark:border-slate-700'
                  }`}
                >
                  {k === 'cpuPercent' ? 'Sort CPU' : k === 'workingSetBytes' ? 'Sort RSS' : 'Sort Private'}
                </button>
              ))}
            </div>
          </div>
          <div className="overflow-x-auto">
            <table className="w-full text-left text-xs font-mono-metric">
              <thead className="border-b border-slate-200 dark:border-slate-800 font-sans text-[11px] uppercase text-slate-500">
                <tr>
                  <th className="py-2 pr-3">PID</th>
                  <th className="py-2 pr-3">Name</th>
                  <th className="py-2 pr-3">User</th>
                  <th className="py-2 pr-3 text-right">CPU %</th>
                  <th className="py-2 pr-3 text-right">Working Set (RSS)</th>
                  <th className="py-2 pr-3 text-right">Private Mem</th>
                  <th className="py-2 text-right">Threads</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100 dark:divide-slate-800/60">
                {filteredProcs.map((p) => (
                  <tr key={p.pid} className="hover:bg-slate-50 dark:hover:bg-slate-800/40">
                    <td className="py-1.5 pr-3 text-slate-500">{p.pid}</td>
                    <td className="py-1.5 pr-3 font-sans font-medium">{p.name}</td>
                    <td className="py-1.5 pr-3 text-slate-400">{p.username || '—'}</td>
                    <td className="py-1.5 pr-3 text-right">{p.cpuPercent.toFixed(1)}%</td>
                    <td className="py-1.5 pr-3 text-right">{formatBytes(p.workingSetBytes)}</td>
                    <td className="py-1.5 pr-3 text-right text-indigo-400">{formatBytes(p.privateBytes)}</td>
                    <td className="py-1.5 text-right">{p.threadCount}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {tab === 'sessions' && (
        <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4">
          {sessions.length === 0 ? (
            <p className="text-xs text-slate-500">No active logged-in sessions reported.</p>
          ) : (
            <table className="w-full text-left text-xs font-mono-metric">
              <thead className="border-b border-slate-200 dark:border-slate-800 font-sans text-[11px] uppercase text-slate-500">
                <tr>
                  <th className="py-2 pr-3">Session ID</th>
                  <th className="py-2 pr-3">Username</th>
                  <th className="py-2 pr-3">Type</th>
                  <th className="py-2 pr-3">Client Host</th>
                  <th className="py-2">State</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100 dark:divide-slate-800/60">
                {sessions.map((s) => (
                  <tr key={`${s.sessionId}-${s.username}`}>
                    <td className="py-1.5 pr-3">{s.sessionId}</td>
                    <td className="py-1.5 pr-3 font-sans font-medium">{s.username}</td>
                    <td className="py-1.5 pr-3">{s.sessionType}</td>
                    <td className="py-1.5 pr-3">{s.clientHost || 'local'}</td>
                    <td className="py-1.5 text-emerald-400">{s.state}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </div>
      )}

      {tab === 'disks' && (
        <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
          {latestDisks.map((d) => {
            const isExcluded = (detail?.excludedDisks ?? []).some((x) => x.toLowerCase() === d.mountPoint.toLowerCase());
            return (
              <div key={d.mountPoint} className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-2">
                <div className="flex items-center justify-between">
                  <div>
                    <span className="font-mono-metric font-semibold text-sm">{d.mountPoint}</span>
                    <span className="ml-2 text-xs text-slate-500">{d.filesystem}</span>
                  </div>
                  {canEdit && (
                    <button
                      onClick={() => toggleExcludeDisk(d.mountPoint)}
                      className={`inline-flex items-center gap-1 rounded px-2 py-1 text-[11px] border ${
                        isExcluded
                          ? 'border-amber-500/40 bg-amber-500/10 text-amber-400'
                          : 'border-slate-300 dark:border-slate-700 text-slate-400 hover:text-slate-200'
                      }`}
                    >
                      <Ban className="h-3 w-3" />
                      {isExcluded ? 'Excluded' : 'Exclude'}
                    </button>
                  )}
                </div>
                <div className="h-2 rounded bg-slate-200 dark:bg-slate-800 overflow-hidden">
                  <div
                    className={`h-full ${d.usedPercent > 85 ? 'bg-rose-500' : d.usedPercent > 70 ? 'bg-amber-500' : 'bg-emerald-500'}`}
                    style={{ width: `${Math.min(100, d.usedPercent)}%` }}
                  />
                </div>
                <div className="flex justify-between font-mono-metric text-xs text-slate-500">
                  <span>{formatBytes(d.usedBytes)} / {formatBytes(d.totalBytes)}</span>
                  <span className="font-semibold text-slate-900 dark:text-slate-100">{d.usedPercent.toFixed(1)}%</span>
                </div>
              </div>
            );
          })}
        </div>
      )}

      {tab === 'network' && (
        <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-4">
          <EChartBox
            height={220}
            option={{
              tooltip: { trigger: 'axis' },
              grid: { left: 56, right: 16, top: 16, bottom: 28 },
              xAxis: {
                type: 'category',
                data: network.map((n) => new Date(n.recordedAtUtc).toLocaleTimeString()),
                axisLabel: { color: axisColor, fontSize: 10 },
              },
              yAxis: {
                type: 'value',
                axisLabel: { color: axisColor, fontSize: 10, formatter: (v: number) => `${formatBytes(v)}/s` },
                splitLine: { lineStyle: { color: gridColor } },
              },
              series: [
                {
                  name: 'Rx B/s',
                  type: 'line',
                  smooth: true,
                  showSymbol: false,
                  data: network.map((n) => n.rxBytesPerSec),
                  lineStyle: { color: '#10b981', width: 2 },
                },
                {
                  name: 'Tx B/s',
                  type: 'line',
                  smooth: true,
                  showSymbol: false,
                  data: network.map((n) => n.txBytesPerSec),
                  lineStyle: { color: '#0ea5e9', width: 2 },
                },
              ],
            }}
          />
          <div className="overflow-x-auto">
            <table className="w-full text-left text-xs font-mono-metric">
              <thead className="border-b border-slate-200 dark:border-slate-800 font-sans text-[11px] uppercase text-slate-500">
                <tr>
                  <th className="py-2 pr-3">Interface</th>
                  <th className="py-2 pr-3">Status</th>
                  <th className="py-2 pr-3">IPv4</th>
                  <th className="py-2 pr-3">MAC</th>
                  <th className="py-2 pr-3 text-right">Speed</th>
                  <th className="py-2 pr-3 text-right">Rx/s</th>
                  <th className="py-2 pr-3 text-right">Tx/s</th>
                  <th className="py-2 text-right">Err/Drop</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100 dark:divide-slate-800/60">
                {network.slice(-10).map((n, i) => (
                  <tr key={`${n.interfaceName}-${i}`}>
                    <td className="py-1.5 pr-3 font-medium">{n.interfaceName}</td>
                    <td className="py-1.5 pr-3 text-emerald-400">{n.status}</td>
                    <td className="py-1.5 pr-3">{n.ipv4Addresses || '—'}</td>
                    <td className="py-1.5 pr-3 text-slate-400">{n.macAddress || '—'}</td>
                    <td className="py-1.5 pr-3 text-right">{n.linkSpeedMbps > 0 ? `${n.linkSpeedMbps} Mbps` : '—'}</td>
                    <td className="py-1.5 pr-3 text-right">{formatBytes(n.rxBytesPerSec)}/s</td>
                    <td className="py-1.5 pr-3 text-right">{formatBytes(n.txBytesPerSec)}/s</td>
                    <td className="py-1.5 text-right">{n.rxErrors + n.txErrors}/{n.rxDrops + n.txDrops}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {tab === 'logs' && (
        <SystemLogsTab serverId={serverId} rangeMinutes={rangeMinutes} darkMode={darkMode} />
      )}
    </div>
  );
}
