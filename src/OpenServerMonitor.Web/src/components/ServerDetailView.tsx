import { useEffect, useMemo, useState } from 'react';
import { Cpu, MemoryStick, ListTree, Users, HardDrive, Network, Ban, Settings2, ScrollText, X, Info, FolderSearch, Cog } from 'lucide-react';
import { apiFetch } from '../api';
import { EChartBox } from './EChartBox';
import { SystemLogsTab } from './SystemLogsTab';
import { SystemInfoTab } from './SystemInfoTab';
import { StorageAnalyzerPanel } from './StorageAnalyzerPanel';
import { ServicesTab } from './ServicesTab';
import {
  formatBytes,
  type CpuMetric,
  type DiskHealthResponse,
  type DiskMetric,
  type MemoryMetric,
  type NetworkMetric,
  type PhysicalDiskHealth,
  type ProcessMetric,
  type ServerDetail,
  type SessionMetric,
  type UserRole,
} from '../types';

type TabKey = 'cpu' | 'memory' | 'processes' | 'sessions' | 'disks' | 'network' | 'services' | 'logs' | 'sysinfo';

const NIC_PALETTE = [
  '#0ea5e9', // Sky
  '#10b981', // Emerald
  '#f59e0b', // Amber
  '#f43f5e', // Rose
  '#8b5cf6', // Violet
  '#06b6d4', // Cyan
  '#84cc16', // Lime
  '#d946ef', // Fuchsia
  '#f97316', // Orange
  '#14b8a6', // Teal
  '#6366f1', // Indigo
  '#ec4899', // Pink
  '#eab308', // Yellow
  '#3b82f6', // Blue
  '#ef4444', // Red
  '#a855f7', // Purple
];

function getInterfaceColor(name: string, index: number): string {
  if (index < NIC_PALETTE.length) return NIC_PALETTE[index];
  // Deterministic golden-angle fallback beyond 16 interfaces
  let hash = index;
  for (let i = 0; i < name.length; i++) hash = (hash * 31 + name.charCodeAt(i)) >>> 0;
  const hue = Math.round(((hash + index) * 137.508) % 360);
  return `hsl(${hue}, 72%, 58%)`;
}

function mediumBadgeClass(mediumLabel: string): string {
  const m = mediumLabel.toLowerCase();
  if (m.includes('nvme')) return 'bg-violet-500/15 text-violet-400 border-violet-500/30';
  if (m.includes('ssd')) return 'bg-sky-500/15 text-sky-400 border-sky-500/30';
  if (m.includes('hdd')) return 'bg-amber-500/15 text-amber-400 border-amber-500/30';
  if (m.includes('sd card')) return 'bg-teal-500/15 text-teal-400 border-teal-500/30';
  if (m.includes('usb')) return 'bg-cyan-500/15 text-cyan-400 border-cyan-500/30';
  if (m.includes('virtual')) return 'bg-slate-500/15 text-slate-400 border-slate-500/30';
  return 'bg-slate-500/15 text-slate-400 border-slate-500/30';
}

function diskHealthBadgeClass(status: string): string {
  switch (status) {
    case 'Healthy':
      return 'bg-emerald-500/15 text-emerald-400 border-emerald-500/30';
    case 'Warning':
      return 'bg-amber-500/15 text-amber-400 border-amber-500/30';
    case 'Critical':
      return 'bg-rose-500/15 text-rose-400 border-rose-500/30';
    default:
      return 'bg-slate-500/15 text-slate-400 border-slate-500/30';
  }
}

function normalizeMountPoint(mp: string): string {
  const trimmed = mp.trim().toLowerCase();
  if (trimmed.length > 1 && (trimmed.endsWith('\\') || trimmed.endsWith('/'))) {
    return trimmed.slice(0, -1);
  }
  return trimmed;
}

function formatPowerOnHours(hours?: number | null): string {
  if (hours == null) return '—';
  const days = Math.floor(hours / 24);
  return `${hours.toLocaleString()} h (${days}d)`;
}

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
  const [diskHealth, setDiskHealth] = useState<DiskHealthResponse | null>(null);
  const [procQuery, setProcQuery] = useState('');
  const [procSort, setProcSort] = useState<'cpuPercent' | 'workingSetBytes' | 'privateBytes'>('cpuPercent');
  const [activeNicsOnly, setActiveNicsOnly] = useState(true);
  const [selectedDisk, setSelectedDisk] = useState<string | null>(null);
  const [analyzeMount, setAnalyzeMount] = useState<string | null>(null);
  const canEdit = userRole === 'PowerUser' || userRole === 'Admin';

  useEffect(() => {
    setSelectedDisk(null);
    setAnalyzeMount(null);
    let active = true;
    const to = new Date();
    const from = new Date(to.getTime() - rangeMinutes * 60_000);
    const qs = `from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}`;

    async function load() {
      try {
        const [d, c, m, dk, pr, ss, nw, dh] = await Promise.all([
          apiFetch<ServerDetail>(`/api/v1/servers/${serverId}`),
          apiFetch<CpuMetric[]>(`/api/v1/servers/${serverId}/metrics/cpu?${qs}`),
          apiFetch<MemoryMetric[]>(`/api/v1/servers/${serverId}/metrics/memory?${qs}`),
          apiFetch<DiskMetric[]>(`/api/v1/servers/${serverId}/metrics/disks?${qs}`),
          apiFetch<ProcessMetric[]>(`/api/v1/servers/${serverId}/metrics/processes?${qs}`),
          apiFetch<SessionMetric[]>(`/api/v1/servers/${serverId}/metrics/sessions?${qs}`),
          apiFetch<NetworkMetric[]>(`/api/v1/servers/${serverId}/metrics/network?${qs}`),
          apiFetch<DiskHealthResponse>(`/api/v1/servers/${serverId}/disk-health`).catch(() => null),
        ]);
        if (!active) return;
        setDetail(d);
        setCpu(c);
        setMemory(m);
        setDisks(dk);
        setProcesses(pr);
        setSessions(ss);
        setNetwork(nw);
        if (dh) setDiskHealth(dh);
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

  const diskHealthByMount = useMemo(() => {
    const map = new Map<string, PhysicalDiskHealth>();
    for (const pd of diskHealth?.disks ?? []) {
      for (const mp of pd.mountPoints ?? []) {
        map.set(normalizeMountPoint(mp), pd);
      }
    }
    return map;
  }, [diskHealth]);

  const storageOverview = useMemo(() => {
    const totalCapacity = latestDisks.reduce((acc, d) => acc + d.totalBytes, 0);
    const totalUsed = latestDisks.reduce((acc, d) => acc + d.usedBytes, 0);
    const totalFree = Math.max(0, totalCapacity - totalUsed);
    return { totalCapacity, totalUsed, totalFree };
  }, [latestDisks]);

  const selectedDiskSeries = useMemo(() => {
    if (!selectedDisk) return [];
    return disks
      .filter((d) => d.mountPoint === selectedDisk)
      .sort((a, b) => a.recordedAtUtc.localeCompare(b.recordedAtUtc));
  }, [disks, selectedDisk]);

  const networkModel = useMemo(() => {
    const byName = new Map<string, NetworkMetric[]>();
    const tsSet = new Set<string>();
    const maxTraffic = new Map<string, number>();

    for (const row of network) {
      tsSet.add(row.recordedAtUtc);
      let list = byName.get(row.interfaceName);
      if (!list) {
        list = [];
        byName.set(row.interfaceName, list);
      }
      list.push(row);
      const t = row.rxBytesPerSec + row.txBytesPerSec;
      if (t > (maxTraffic.get(row.interfaceName) ?? 0)) maxTraffic.set(row.interfaceName, t);
    }

    const timestamps = Array.from(tsSet).sort();
    const latestAll: NetworkMetric[] = Array.from(byName.values())
      .map((list) => list[list.length - 1])
      .sort((a, b) => {
        const trafficDiff = (maxTraffic.get(b.interfaceName) ?? 0) - (maxTraffic.get(a.interfaceName) ?? 0);
        if (trafficDiff !== 0) return trafficDiff;
        const aUp = a.status === 'Up' ? 1 : 0;
        const bUp = b.status === 'Up' ? 1 : 0;
        if (bUp !== aUp) return bUp - aUp;
        return a.interfaceName.localeCompare(b.interfaceName);
      });

    const colorMap = new Map<string, string>();
    latestAll.forEach((n, idx) => colorMap.set(n.interfaceName, getInterfaceColor(n.interfaceName, idx)));

    const activeList = latestAll.filter(
      (n) => n.status === 'Up' || (maxTraffic.get(n.interfaceName) ?? 0) > 0
    );
    const visibleInterfaces =
      activeNicsOnly && activeList.length > 0 ? activeList : latestAll;

    const series = visibleInterfaces.flatMap((nic) => {
      const color = colorMap.get(nic.interfaceName) ?? '#0ea5e9';
      const rowsByTs = new Map<string, NetworkMetric>();
      for (const r of byName.get(nic.interfaceName) ?? []) rowsByTs.set(r.recordedAtUtc, r);

      return [
        {
          name: `${nic.interfaceName} Rx`,
          type: 'line' as const,
          smooth: true,
          showSymbol: false,
          data: timestamps.map((ts) => rowsByTs.get(ts)?.rxBytesPerSec ?? null),
          lineStyle: { color, width: 2 },
          itemStyle: { color },
        },
        {
          name: `${nic.interfaceName} Tx`,
          type: 'line' as const,
          smooth: true,
          showSymbol: false,
          data: timestamps.map((ts) => rowsByTs.get(ts)?.txBytesPerSec ?? null),
          lineStyle: { color, width: 1.5, type: 'dashed' as const },
          itemStyle: { color },
        },
      ];
    });

    return {
      timestamps,
      visibleInterfaces,
      totalCount: latestAll.length,
      colorMap,
      series,
    };
  }, [network, activeNicsOnly]);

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
    { key: 'services', label: 'Services', icon: <Cog className="h-3.5 w-3.5" /> },
    { key: 'logs', label: 'System Logs', icon: <ScrollText className="h-3.5 w-3.5" /> },
    { key: 'sysinfo', label: 'System Info', icon: <Info className="h-3.5 w-3.5" /> },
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
        <div className="space-y-4">
          {/* Cross-Device Storage Consumption Visual Overview */}
          {latestDisks.length > 0 && (
            <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-3">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <h3 className="text-xs font-semibold uppercase tracking-wider text-slate-500 dark:text-slate-400">
                  Storage Consumption Across Devices ({latestDisks.length})
                </h3>
                <div className="font-mono-metric text-xs text-slate-500 dark:text-slate-400 flex flex-wrap gap-3">
                  <span>Total: <strong className="text-slate-900 dark:text-slate-100">{formatBytes(storageOverview.totalCapacity)}</strong></span>
                  <span>Used: <strong className="text-indigo-400">{formatBytes(storageOverview.totalUsed)}</strong></span>
                  <span>Free: <strong className="text-emerald-400">{formatBytes(storageOverview.totalFree)}</strong></span>
                </div>
              </div>
              <EChartBox
                height={Math.max(180, latestDisks.length * 36 + 56)}
                option={{
                  tooltip: {
                    trigger: 'axis',
                    axisPointer: { type: 'shadow' },
                    valueFormatter: (v) => (typeof v === 'number' ? formatBytes(v) : '—'),
                  },
                  legend: { bottom: 0, textStyle: { color: axisColor, fontSize: 10 } },
                  grid: { left: 72, right: 20, top: 10, bottom: 34 },
                  xAxis: {
                    type: 'value',
                    axisLabel: { color: axisColor, fontSize: 10, formatter: (v: number) => formatBytes(v) },
                    splitLine: { lineStyle: { color: gridColor } },
                  },
                  yAxis: {
                    type: 'category',
                    data: latestDisks.map((d) => d.mountPoint),
                    axisLabel: { color: axisColor, fontSize: 11 },
                  },
                  series: [
                    {
                      name: 'Used',
                      type: 'bar',
                      stack: 'storage',
                      data: latestDisks.map((d) => d.usedBytes),
                      itemStyle: { color: '#6366f1' },
                      barMaxWidth: 20,
                    },
                    {
                      name: 'Free',
                      type: 'bar',
                      stack: 'storage',
                      data: latestDisks.map((d) => d.freeBytes),
                      itemStyle: { color: darkMode ? '#1e293b' : '#cbd5e1' },
                      barMaxWidth: 20,
                    },
                  ],
                }}
              />
            </div>
          )}

          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            {latestDisks.map((d) => {
              const isExcluded = (detail?.excludedDisks ?? []).some((x) => x.toLowerCase() === d.mountPoint.toLowerCase());
              const isSelected = selectedDisk === d.mountPoint;
              const phys = diskHealthByMount.get(normalizeMountPoint(d.mountPoint));
              return (
                <div
                  key={d.mountPoint}
                  onClick={() => setSelectedDisk(isSelected ? null : d.mountPoint)}
                  className={`cursor-pointer rounded-lg border bg-white dark:bg-slate-900 p-4 space-y-2 transition ${
                    isSelected
                      ? 'border-indigo-500 ring-1 ring-indigo-500/40'
                      : 'border-slate-200 dark:border-slate-800 hover:border-slate-400 dark:hover:border-slate-600'
                  }`}
                >
                  <div className="flex items-center justify-between gap-2">
                    <div className="flex flex-wrap items-center gap-2">
                      <span className="font-mono-metric font-semibold text-sm">{d.mountPoint}</span>
                      <span className="text-xs text-slate-500">{d.filesystem}</span>
                      {phys && (
                        <span className={`inline-flex items-center rounded border px-1.5 py-0.5 text-[10px] font-medium ${mediumBadgeClass(phys.mediumLabel)}`}>
                          {phys.mediumLabel}
                        </span>
                      )}
                      {phys?.temperatureC != null && (
                        <span className="font-mono-metric text-[10px] text-slate-400">
                          {phys.temperatureC.toFixed(0)}°C
                        </span>
                      )}
                      {phys?.lifeRemainingPercent != null && (
                        <span className={`font-mono-metric text-[10px] ${
                          phys.lifeRemainingPercent <= 15 ? 'text-rose-400' : phys.lifeRemainingPercent <= 30 ? 'text-amber-400' : 'text-emerald-400'
                        }`}>
                          {phys.lifeRemainingPercent.toFixed(0)}% life
                        </span>
                      )}
                    </div>
                    <div className="flex items-center gap-1.5 shrink-0">
                      <button
                        onClick={(e) => {
                          e.stopPropagation();
                          setAnalyzeMount(d.mountPoint);
                        }}
                        className={`inline-flex items-center gap-1 rounded px-2 py-1 text-[11px] border ${
                          analyzeMount === d.mountPoint
                            ? 'border-indigo-500/60 bg-indigo-500/15 text-indigo-400'
                            : 'border-slate-300 dark:border-slate-700 text-slate-400 hover:text-indigo-400 hover:border-indigo-500/40'
                        }`}
                      >
                        <FolderSearch className="h-3 w-3" />
                        Analyze
                      </button>
                      {canEdit && (
                        <button
                          onClick={(e) => {
                            e.stopPropagation();
                            toggleExcludeDisk(d.mountPoint);
                          }}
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
                  <div className="flex justify-between font-mono-metric text-[11px] text-slate-400 pt-1 border-t border-slate-100 dark:border-slate-800/60">
                    <span>R: {formatBytes(d.readBytesPerSec)}/s · W: {formatBytes(d.writeBytesPerSec)}/s</span>
                    <span className="font-sans text-[10px] text-indigo-400">{isSelected ? 'Selected' : 'Click for I/O graph'}</span>
                  </div>
                </div>
              );
            })}
          </div>

          {selectedDisk && (
            <div className="rounded-lg border border-indigo-500/40 bg-white dark:bg-slate-900 p-4 space-y-4">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div>
                  <h3 className="text-sm font-semibold">
                    Disk I/O — <span className="font-mono-metric text-indigo-400">{selectedDisk}</span>
                  </h3>
                  {selectedDiskSeries.length > 0 && (() => {
                    const last = selectedDiskSeries[selectedDiskSeries.length - 1];
                    return (
                      <p className="font-mono-metric text-[11px] text-slate-500 mt-0.5">
                        Read: {formatBytes(last.readBytesPerSec)}/s ({last.readIops.toFixed(1)} IOPS) · Write: {formatBytes(last.writeBytesPerSec)}/s ({last.writeIops.toFixed(1)} IOPS)
                      </p>
                    );
                  })()}
                </div>
                <button
                  onClick={() => setSelectedDisk(null)}
                  className="inline-flex items-center gap-1 rounded border border-slate-300 dark:border-slate-700 px-2 py-1 text-xs hover:bg-slate-100 dark:hover:bg-slate-800"
                >
                  <X className="h-3.5 w-3.5" /> Close
                </button>
              </div>

              <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
                <div>
                  <h4 className="text-[11px] font-semibold uppercase tracking-wider text-slate-500 mb-2">Throughput (B/s)</h4>
                  <EChartBox
                    height={230}
                    option={{
                      tooltip: {
                        trigger: 'axis',
                        valueFormatter: (v) => (typeof v === 'number' ? `${formatBytes(v)}/s` : '—'),
                      },
                      legend: { bottom: 0, textStyle: { color: axisColor, fontSize: 10 } },
                      grid: { left: 64, right: 16, top: 14, bottom: 38 },
                      xAxis: {
                        type: 'category',
                        data: selectedDiskSeries.map((x) => new Date(x.recordedAtUtc).toLocaleTimeString()),
                        axisLabel: { color: axisColor, fontSize: 10 },
                      },
                      yAxis: {
                        type: 'value',
                        axisLabel: { color: axisColor, fontSize: 10, formatter: (v: number) => `${formatBytes(v)}/s` },
                        splitLine: { lineStyle: { color: gridColor } },
                      },
                      series: [
                        {
                          name: 'Read B/s',
                          type: 'line',
                          smooth: true,
                          showSymbol: false,
                          data: selectedDiskSeries.map((x) => x.readBytesPerSec),
                          lineStyle: { color: '#10b981', width: 2 },
                          areaStyle: { color: 'rgba(16,185,129,0.14)' },
                        },
                        {
                          name: 'Write B/s',
                          type: 'line',
                          smooth: true,
                          showSymbol: false,
                          data: selectedDiskSeries.map((x) => x.writeBytesPerSec),
                          lineStyle: { color: '#0ea5e9', width: 2 },
                          areaStyle: { color: 'rgba(14,165,233,0.14)' },
                        },
                      ],
                    }}
                  />
                </div>

                <div>
                  <h4 className="text-[11px] font-semibold uppercase tracking-wider text-slate-500 mb-2">IOPS</h4>
                  <EChartBox
                    height={230}
                    option={{
                      tooltip: {
                        trigger: 'axis',
                        valueFormatter: (v) => (typeof v === 'number' ? `${v.toFixed(1)} IOPS` : '—'),
                      },
                      legend: { bottom: 0, textStyle: { color: axisColor, fontSize: 10 } },
                      grid: { left: 48, right: 16, top: 14, bottom: 38 },
                      xAxis: {
                        type: 'category',
                        data: selectedDiskSeries.map((x) => new Date(x.recordedAtUtc).toLocaleTimeString()),
                        axisLabel: { color: axisColor, fontSize: 10 },
                      },
                      yAxis: {
                        type: 'value',
                        axisLabel: { color: axisColor, fontSize: 10 },
                        splitLine: { lineStyle: { color: gridColor } },
                      },
                      series: [
                        {
                          name: 'Read IOPS',
                          type: 'line',
                          smooth: true,
                          showSymbol: false,
                          data: selectedDiskSeries.map((x) => x.readIops),
                          lineStyle: { color: '#f59e0b', width: 2 },
                        },
                        {
                          name: 'Write IOPS',
                          type: 'line',
                          smooth: true,
                          showSymbol: false,
                          data: selectedDiskSeries.map((x) => x.writeIops),
                          lineStyle: { color: '#f43f5e', width: 2 },
                        },
                      ],
                    }}
                  />
                </div>
              </div>
            </div>
          )}

          {/* WinDirStat-Style Storage Space Analyzer */}
          {analyzeMount && (
            <StorageAnalyzerPanel
              serverId={serverId}
              mountPoint={analyzeMount}
              availableMounts={latestDisks.map((d) => d.mountPoint)}
              canAnalyze={canEdit}
              darkMode={darkMode}
              onSelectMount={(mp) => setAnalyzeMount(mp)}
              onClose={() => setAnalyzeMount(null)}
            />
          )}

          {/* Physical Disks & S.M.A.R.T. Health */}
          <div className="space-y-3 pt-2">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <h3 className="text-xs font-semibold uppercase tracking-wider text-slate-500 dark:text-slate-400">
                Physical Disks &amp; S.M.A.R.T. Health ({diskHealth?.disks.length ?? 0})
              </h3>
              {diskHealth?.collectedAtUtc && (
                <span className="font-mono-metric text-[11px] text-slate-500">
                  Updated {new Date(diskHealth.collectedAtUtc).toLocaleString()}
                </span>
              )}
            </div>

            {!diskHealth?.available || diskHealth.disks.length === 0 ? (
              <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 text-xs text-slate-500">
                Physical disk medium type and S.M.A.R.T. health data has not been reported yet. The agent collects this read-only snapshot on startup and every 15 minutes.
              </div>
            ) : (
              <div className="grid grid-cols-1 xl:grid-cols-2 gap-4">
                {diskHealth.disks.map((pd) => {
                  const life = pd.lifeRemainingPercent;
                  const errTotal = (pd.reallocatedSectors ?? 0) + (pd.pendingSectors ?? 0) + (pd.mediaErrors ?? 0);
                  return (
                    <div
                      key={pd.deviceId}
                      className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-3"
                    >
                      <div className="flex flex-wrap items-start justify-between gap-2">
                        <div className="min-w-0">
                          <div className="flex flex-wrap items-center gap-2">
                            <span className="font-semibold text-sm truncate">{pd.model || pd.deviceId}</span>
                            <span className={`inline-flex items-center rounded border px-1.5 py-0.5 text-[10px] font-medium ${mediumBadgeClass(pd.mediumLabel)}`}>
                              {pd.mediumLabel}
                            </span>
                          </div>
                          <div className="font-mono-metric text-[11px] text-slate-500 mt-0.5 flex flex-wrap items-center gap-x-2 gap-y-0.5">
                            <span>{pd.deviceId}</span>
                            {pd.sizeBytes > 0 && <span>· {formatBytes(pd.sizeBytes)}</span>}
                            {pd.serialNumber && <span>· S/N {pd.serialNumber}</span>}
                            {pd.firmwareVersion && <span>· FW {pd.firmwareVersion}</span>}
                          </div>
                        </div>
                        <span className={`inline-flex items-center rounded-full border px-2 py-0.5 text-[11px] font-medium ${diskHealthBadgeClass(pd.healthStatus)}`}>
                          {pd.healthStatus}
                        </span>
                      </div>

                      {pd.mountPoints.length > 0 && (
                        <div className="flex flex-wrap items-center gap-1.5">
                          <span className="text-[10px] uppercase tracking-wider text-slate-500">Mounts:</span>
                          {pd.mountPoints.map((mp) => (
                            <span
                              key={mp}
                              className="font-mono-metric rounded bg-slate-100 dark:bg-slate-800 px-1.5 py-0.5 text-[10px]"
                            >
                              {mp}
                            </span>
                          ))}
                        </div>
                      )}

                      {life != null && (
                        <div className="space-y-1">
                          <div className="flex justify-between text-[11px]">
                            <span className="text-slate-500">Life Remaining</span>
                            <span className={`font-mono-metric font-semibold ${
                              life <= 15 ? 'text-rose-400' : life <= 30 ? 'text-amber-400' : 'text-emerald-400'
                            }`}>
                              {life.toFixed(1)}%
                            </span>
                          </div>
                          <div className="h-2 rounded bg-slate-200 dark:bg-slate-800 overflow-hidden">
                            <div
                              className={`h-full ${life <= 15 ? 'bg-rose-500' : life <= 30 ? 'bg-amber-500' : 'bg-emerald-500'}`}
                              style={{ width: `${Math.min(100, Math.max(0, life))}%` }}
                            />
                          </div>
                        </div>
                      )}

                      <div className="grid grid-cols-2 sm:grid-cols-3 gap-2 font-mono-metric text-xs pt-1 border-t border-slate-100 dark:border-slate-800/60">
                        <div>
                          <div className="font-sans text-[10px] uppercase text-slate-500">Bytes Written</div>
                          <div>{pd.totalBytesWritten != null ? formatBytes(pd.totalBytesWritten) : '—'}</div>
                        </div>
                        <div>
                          <div className="font-sans text-[10px] uppercase text-slate-500">Bytes Read</div>
                          <div>{pd.totalBytesRead != null ? formatBytes(pd.totalBytesRead) : '—'}</div>
                        </div>
                        <div>
                          <div className="font-sans text-[10px] uppercase text-slate-500">Temperature</div>
                          <div>{pd.temperatureC != null ? `${pd.temperatureC.toFixed(0)} °C` : '—'}</div>
                        </div>
                        <div>
                          <div className="font-sans text-[10px] uppercase text-slate-500">Power-On Hours</div>
                          <div>{formatPowerOnHours(pd.powerOnHours)}</div>
                        </div>
                        <div>
                          <div className="font-sans text-[10px] uppercase text-slate-500">Power Cycles</div>
                          <div>{pd.powerCycleCount != null ? pd.powerCycleCount.toLocaleString() : '—'}</div>
                        </div>
                        <div>
                          <div className="font-sans text-[10px] uppercase text-slate-500">Errors (R/P/M)</div>
                          <div className={errTotal > 0 ? 'text-amber-400 font-semibold' : ''}>
                            {pd.reallocatedSectors ?? '—'} / {pd.pendingSectors ?? '—'} / {pd.mediaErrors ?? '—'}
                          </div>
                        </div>
                      </div>

                      <div className="flex flex-wrap items-center justify-between gap-2 text-[10px] text-slate-500">
                        <span>Source: <span className="font-mono-metric">{pd.dataSource || 'unknown'}</span></span>
                        {!pd.smartSupported && (
                          <span className="text-amber-400/80">
                            S.M.A.R.T. unavailable (virtual disk, missing smartctl, or restricted privileges)
                          </span>
                        )}
                      </div>
                    </div>
                  );
                })}
              </div>
            )}
          </div>
        </div>
      )}

      {tab === 'network' && (
        <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-4">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="text-xs text-slate-500 dark:text-slate-400">
              Showing <span className="font-mono-metric font-semibold text-slate-900 dark:text-slate-100">{networkModel.visibleInterfaces.length}</span> of{' '}
              <span className="font-mono-metric">{networkModel.totalCount}</span> interfaces
              <span className="ml-2 text-[11px]">(solid = Rx, dashed = Tx)</span>
            </div>
            <label className="inline-flex items-center gap-2 text-xs cursor-pointer">
              <input
                type="checkbox"
                checked={activeNicsOnly}
                onChange={(e) => setActiveNicsOnly(e.target.checked)}
              />
              Active / traffic only
            </label>
          </div>

          <EChartBox
            height={280}
            option={{
              tooltip: {
                trigger: 'axis',
                valueFormatter: (value) => (typeof value === 'number' ? `${formatBytes(value)}/s` : '—'),
              },
              legend: {
                type: 'scroll',
                bottom: 0,
                textStyle: { color: axisColor, fontSize: 10 },
              },
              grid: { left: 64, right: 16, top: 16, bottom: 52 },
              xAxis: {
                type: 'category',
                data: networkModel.timestamps.map((ts) => new Date(ts).toLocaleTimeString()),
                axisLabel: { color: axisColor, fontSize: 10 },
              },
              yAxis: {
                type: 'value',
                axisLabel: { color: axisColor, fontSize: 10, formatter: (v: number) => `${formatBytes(v)}/s` },
                splitLine: { lineStyle: { color: gridColor } },
              },
              series: networkModel.series,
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
                {networkModel.visibleInterfaces.map((n) => {
                  const color = networkModel.colorMap.get(n.interfaceName) ?? '#0ea5e9';
                  const statusColor =
                    n.status === 'Up'
                      ? 'text-emerald-400'
                      : n.status === 'Down'
                        ? 'text-rose-400'
                        : 'text-slate-400';
                  return (
                    <tr key={n.interfaceName} className="hover:bg-slate-50 dark:hover:bg-slate-800/40">
                      <td className="py-1.5 pr-3 font-medium">
                        <span className="inline-flex items-center gap-2">
                          <span className="h-2.5 w-2.5 rounded-full shrink-0" style={{ backgroundColor: color }} />
                          <span>{n.interfaceName}</span>
                        </span>
                      </td>
                      <td className={`py-1.5 pr-3 ${statusColor}`}>{n.status}</td>
                      <td className="py-1.5 pr-3">{n.ipv4Addresses || '—'}</td>
                      <td className="py-1.5 pr-3 text-slate-400">{n.macAddress || '—'}</td>
                      <td className="py-1.5 pr-3 text-right">{n.linkSpeedMbps > 0 ? `${n.linkSpeedMbps} Mbps` : '—'}</td>
                      <td className="py-1.5 pr-3 text-right">{formatBytes(n.rxBytesPerSec)}/s</td>
                      <td className="py-1.5 pr-3 text-right">{formatBytes(n.txBytesPerSec)}/s</td>
                      <td className="py-1.5 text-right">{n.rxErrors + n.txErrors}/{n.rxDrops + n.txDrops}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {tab === 'services' && (
        <ServicesTab serverId={serverId} darkMode={darkMode} />
      )}

      {tab === 'logs' && (
        <SystemLogsTab serverId={serverId} rangeMinutes={rangeMinutes} darkMode={darkMode} />
      )}

      {tab === 'sysinfo' && (
        <SystemInfoTab serverId={serverId} darkMode={darkMode} />
      )}
    </div>
  );
}
