import { useCallback, useEffect, useMemo, useState } from 'react';
import { AllCommunityModule, ModuleRegistry, themeQuartz, colorSchemeDarkBlue, colorSchemeLight, type ColDef } from 'ag-grid-community';
import { AgGridReact } from 'ag-grid-react';
import {
  AlertTriangle,
  CalendarClock,
  Cog,
  Download,
  Loader2,
  RefreshCw,
  ScrollText,
  Search,
  X,
} from 'lucide-react';
import { apiFetch, getToken } from '../api';
import {
  formatBytes,
  type ScheduledTaskItem,
  type ServiceItem,
  type ServiceLogFetchResponse,
  type ServiceLogLine,
  type ServicesResponse,
} from '../types';

ModuleRegistry.registerModules([AllCommunityModule]);

interface ServicesTabProps {
  serverId: string;
  darkMode: boolean;
}

type WinSubTab = 'services' | 'tasks';
type ServiceFilter = 'all' | 'running' | 'failed' | 'stopped' | 'enabled' | 'disabled';
type TaskFilter = 'all' | 'ready' | 'running' | 'disabled' | 'failed';

function statusPillClass(status: string, isFailed: boolean): string {
  const s = status.toLowerCase();
  if (isFailed || s === 'failed') return 'bg-rose-500/15 text-rose-400 border-rose-500/40';
  if (s === 'running' || s === 'active') return 'bg-emerald-500/15 text-emerald-400 border-emerald-500/40';
  if (s === 'paused' || s === 'reloading' || s === 'queued') return 'bg-amber-500/15 text-amber-400 border-amber-500/40';
  return 'bg-slate-500/15 text-slate-400 border-slate-600/40';
}

function logLevelBadgeClass(level: string): string {
  const l = level.toLowerCase();
  if (l === 'critical') return 'bg-rose-600/25 text-rose-300 border-rose-500/40';
  if (l === 'error') return 'bg-rose-500/15 text-rose-400 border-rose-500/30';
  if (l === 'warning') return 'bg-amber-500/15 text-amber-400 border-amber-500/30';
  return 'bg-sky-500/15 text-sky-400 border-sky-500/30';
}

export function ServicesTab({ serverId, darkMode }: ServicesTabProps) {
  const [data, setData] = useState<ServicesResponse | null>(null);
  const [loading, setLoading] = useState(false);
  const [exporting, setExporting] = useState(false);
  const [winSubTab, setWinSubTab] = useState<WinSubTab>('services');
  const [serviceFilter, setServiceFilter] = useState<ServiceFilter>('all');
  const [taskFilter, setTaskFilter] = useState<TaskFilter>('all');
  const [quickFilter, setQuickFilter] = useState('');

  const [selectedService, setSelectedService] = useState<ServiceItem | null>(null);
  const [selectedTask, setSelectedTask] = useState<ScheduledTaskItem | null>(null);

  const [fetchedLogs, setFetchedLogs] = useState<ServiceLogFetchResponse | null>(null);
  const [fetchingLogs, setFetchingLogs] = useState(false);

  const loadServices = useCallback(async () => {
    setLoading(true);
    try {
      const resp = await apiFetch<ServicesResponse>(`/api/v1/servers/${serverId}/services`);
      setData(resp);
    } catch {
      // ignore transient error
    } finally {
      setLoading(false);
    }
  }, [serverId]);

  useEffect(() => {
    setSelectedService(null);
    setSelectedTask(null);
    setFetchedLogs(null);
    loadServices();
  }, [loadServices]);

  const loadFetchedServiceLogs = useCallback(
    async (serviceName: string) => {
      try {
        const resp = await apiFetch<ServiceLogFetchResponse>(
          `/api/v1/servers/${serverId}/services/logs?name=${encodeURIComponent(serviceName)}`
        );
        setFetchedLogs(resp);
      } catch {
        // ignore transient error
      }
    },
    [serverId]
  );

  useEffect(() => {
    if (!selectedService) {
      setFetchedLogs(null);
      return;
    }
    loadFetchedServiceLogs(selectedService.name);
  }, [selectedService, loadFetchedServiceLogs]);

  // Poll while on-demand service log fetch is Pending/Running
  useEffect(() => {
    if (!selectedService || !fetchedLogs) return;
    if (fetchedLogs.status !== 'Pending' && fetchedLogs.status !== 'Running') return;
    const id = window.setInterval(() => loadFetchedServiceLogs(selectedService.name), 2500);
    return () => window.clearInterval(id);
  }, [selectedService, fetchedLogs, loadFetchedServiceLogs]);

  async function handleFetchLatestLogs() {
    if (!selectedService) return;
    setFetchingLogs(true);
    try {
      await apiFetch(`/api/v1/servers/${serverId}/services/logs`, {
        method: 'POST',
        body: JSON.stringify({ serviceName: selectedService.name, maxLines: 100 }),
      });
      await loadFetchedServiceLogs(selectedService.name);
    } finally {
      setFetchingLogs(false);
    }
  }

  async function handleExport() {
    setExporting(true);
    try {
      const token = getToken();
      const resp = await fetch(`/api/v1/servers/${serverId}/services/export`, {
        headers: token ? { Authorization: `Bearer ${token}` } : {},
      });
      if (!resp.ok) return;
      const blob = await resp.blob();
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = `services-${serverId.slice(0, 8)}.xlsx`;
      a.click();
    } finally {
      setExporting(false);
    }
  }

  const isWindows = (data?.osType ?? '').toLowerCase() === 'windows' || (data?.scheduledTasks.length ?? 0) > 0;
  const services = data?.services ?? [];
  const tasks = data?.scheduledTasks ?? [];

  const serviceCounts = useMemo(() => {
    let running = 0, failed = 0, stopped = 0, enabled = 0, disabled = 0;
    for (const s of services) {
      const st = s.status.toLowerCase();
      const su = s.startupType.toLowerCase();
      if (st === 'running' || st === 'active') running++;
      else stopped++;
      if (s.isFailed || st === 'failed') failed++;
      if (su === 'enabled' || su.startsWith('auto')) enabled++;
      if (su === 'disabled') disabled++;
    }
    return { total: services.length, running, failed, stopped, enabled, disabled };
  }, [services]);

  const filteredServices = useMemo(() => {
    return services.filter((s) => {
      const st = s.status.toLowerCase();
      const su = s.startupType.toLowerCase();
      switch (serviceFilter) {
        case 'running': return st === 'running' || st === 'active';
        case 'failed': return s.isFailed || st === 'failed';
        case 'stopped': return st !== 'running' && st !== 'active';
        case 'enabled': return su === 'enabled' || su.startsWith('auto');
        case 'disabled': return su === 'disabled';
        default: return true;
      }
    });
  }, [services, serviceFilter]);

  const taskCounts = useMemo(() => {
    let ready = 0, running = 0, disabled = 0, failed = 0;
    for (const t of tasks) {
      const st = t.state.toLowerCase();
      if (st === 'ready') ready++;
      else if (st === 'running') running++;
      else if (st === 'disabled') disabled++;
      if (t.lastTaskResult != null && t.lastTaskResult !== 0 && t.lastTaskResult !== 0x41300 && t.lastTaskResult !== 0x41301 && t.lastTaskResult !== 0x41303) {
        failed++;
      }
    }
    return { total: tasks.length, ready, running, disabled, failed };
  }, [tasks]);

  const filteredTasks = useMemo(() => {
    return tasks.filter((t) => {
      const st = t.state.toLowerCase();
      switch (taskFilter) {
        case 'ready': return st === 'ready';
        case 'running': return st === 'running';
        case 'disabled': return st === 'disabled';
        case 'failed':
          return t.lastTaskResult != null && t.lastTaskResult !== 0 && t.lastTaskResult !== 0x41300 && t.lastTaskResult !== 0x41301 && t.lastTaskResult !== 0x41303;
        default: return true;
      }
    });
  }, [tasks, taskFilter]);

  const gridTheme = useMemo(
    () => themeQuartz.withPart(darkMode ? colorSchemeDarkBlue : colorSchemeLight),
    [darkMode]
  );

  const serviceCols = useMemo<ColDef<ServiceItem>[]>(() => {
    if (isWindows) {
      return [
        { field: 'displayName', headerName: 'Display Name', flex: 1.4, minWidth: 200, filter: true },
        { field: 'name', headerName: 'Service Name', width: 170, filter: true },
        {
          field: 'status',
          headerName: 'Status',
          width: 120,
          filter: true,
          cellRenderer: (p: { data?: ServiceItem }) => {
            if (!p.data) return null;
            return (
              <div className="flex items-center h-full">
                <span className={`inline-flex items-center justify-center h-5 px-2 leading-none rounded-full border text-[10px] font-medium ${statusPillClass(p.data.status, p.data.isFailed)}`}>
                  {p.data.isFailed ? 'Failed' : p.data.status}
                </span>
              </div>
            );
          },
        },
        { field: 'startupType', headerName: 'Startup', width: 110, filter: true },
        { field: 'account', headerName: 'Account', width: 140, filter: true },
        { field: 'pid', headerName: 'PID', width: 85, valueFormatter: (p) => (p.value ? String(p.value) : '—') },
        { field: 'exitCode', headerName: 'Exit Code', width: 95, valueFormatter: (p) => (p.value != null ? String(p.value) : '—') },
        { field: 'failureReason', headerName: 'Stopped / Failure Reason', flex: 2, minWidth: 220, filter: true },
      ];
    }

    return [
      { field: 'name', headerName: 'Unit Name', flex: 1.2, minWidth: 210, filter: true },
      { field: 'description', headerName: 'Description', flex: 1.8, minWidth: 220, filter: true },
      {
        field: 'status',
        headerName: 'Status',
        width: 145,
        filter: true,
        cellRenderer: (p: { data?: ServiceItem }) => {
          if (!p.data) return null;
          const label = p.data.subState ? `${p.data.status} (${p.data.subState})` : p.data.status;
          return (
            <div className="flex items-center h-full">
              <span className={`inline-flex items-center justify-center h-5 px-2 leading-none rounded-full border text-[10px] font-medium ${statusPillClass(p.data.status, p.data.isFailed)}`}>
                {label}
              </span>
            </div>
          );
        },
      },
      { field: 'startupType', headerName: 'Startup', width: 110, filter: true },
      { field: 'pid', headerName: 'PID', width: 85, valueFormatter: (p) => (p.value ? String(p.value) : '—') },
      { field: 'memoryBytes', headerName: 'Memory', width: 110, valueFormatter: (p) => (p.value ? formatBytes(Number(p.value)) : '—') },
      { field: 'failureReason', headerName: 'Failure Reason', flex: 1.4, minWidth: 180, filter: true },
    ];
  }, [isWindows]);

  const taskCols = useMemo<ColDef<ScheduledTaskItem>[]>(
    () => [
      { field: 'name', headerName: 'Task Name', flex: 1.4, minWidth: 210, filter: true },
      { field: 'path', headerName: 'Path', flex: 1.2, minWidth: 180, filter: true },
      {
        field: 'state',
        headerName: 'State',
        width: 110,
        filter: true,
        cellRenderer: (p: { value: string }) => (
          <div className="flex items-center h-full">
            <span className={`inline-flex items-center justify-center h-5 px-2 leading-none rounded-full border text-[10px] font-medium ${statusPillClass(p.value ?? '', false)}`}>
              {p.value}
            </span>
          </div>
        ),
      },
      {
        field: 'lastRunTimeUtc',
        headerName: 'Last Run',
        width: 170,
        valueFormatter: (p) => (p.value ? new Date(String(p.value)).toLocaleString() : 'Never'),
      },
      {
        field: 'nextRunTimeUtc',
        headerName: 'Next Run',
        width: 170,
        valueFormatter: (p) => (p.value ? new Date(String(p.value)).toLocaleString() : '—'),
      },
      {
        field: 'lastTaskResultText',
        headerName: 'Last Result',
        flex: 1.2,
        minWidth: 170,
        filter: true,
        cellClass: (p) => {
          const code = p.data?.lastTaskResult;
          if (code != null && code !== 0 && code !== 0x41300 && code !== 0x41301 && code !== 0x41303) {
            return 'text-rose-400 font-medium';
          }
          return 'text-emerald-400';
        },
      },
      { field: 'numberOfMissedRuns', headerName: 'Missed', width: 85 },
    ],
    []
  );

  const defaultColDef = useMemo<ColDef>(() => ({ sortable: true, resizable: true }), []);

  const displayedLogLines: ServiceLogLine[] = useMemo(() => {
    if (fetchedLogs?.status === 'Completed' && fetchedLogs.lines.length > 0)
      return fetchedLogs.lines;
    return selectedService?.recentLogs ?? [];
  }, [fetchedLogs, selectedService]);

  const isFetchingLogs = fetchingLogs || fetchedLogs?.status === 'Pending' || fetchedLogs?.status === 'Running';

  if (!data || !data.available) {
    return (
      <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-8 text-center space-y-3">
        <Cog className="h-8 w-8 text-slate-500 mx-auto" />
        <p className="text-sm font-medium">Services snapshot not collected yet</p>
        <p className="text-xs text-slate-500">
          The agent collects {isWindows ? 'Windows Services & Scheduled Tasks' : 'systemd services'} read-only on startup and every 5 minutes.
        </p>
        <button
          onClick={loadServices}
          className="inline-flex items-center gap-1.5 rounded-md border border-slate-300 dark:border-slate-700 px-3 py-1.5 text-xs hover:bg-slate-100 dark:hover:bg-slate-800"
        >
          <RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} /> Check Again
        </button>
      </div>
    );
  }

  return (
    <div className="space-y-4">
      {/* Top Toolbar */}
      <div className="flex flex-wrap items-center justify-between gap-2.5 rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-3">
        <div className="flex flex-wrap items-center gap-2">
          {isWindows ? (
            <div className="flex items-center gap-1 mr-2">
              <button
                onClick={() => { setWinSubTab('services'); setSelectedTask(null); }}
                className={`inline-flex items-center gap-1.5 rounded-md px-3 py-1.5 text-xs font-medium transition ${
                  winSubTab === 'services' ? 'bg-indigo-600 text-white' : 'text-slate-500 hover:bg-slate-100 dark:hover:bg-slate-800'
                }`}
              >
                <Cog className="h-3.5 w-3.5" /> Windows Services ({serviceCounts.total})
              </button>
              <button
                onClick={() => { setWinSubTab('tasks'); setSelectedService(null); }}
                className={`inline-flex items-center gap-1.5 rounded-md px-3 py-1.5 text-xs font-medium transition ${
                  winSubTab === 'tasks' ? 'bg-indigo-600 text-white' : 'text-slate-500 hover:bg-slate-100 dark:hover:bg-slate-800'
                }`}
              >
                <CalendarClock className="h-3.5 w-3.5" /> Scheduled Tasks ({taskCounts.total})
              </button>
            </div>
          ) : (
            <div className="text-xs font-semibold flex items-center gap-1.5 mr-2">
              <Cog className="h-3.5 w-3.5 text-indigo-400" />
              systemd Services ({serviceCounts.total})
            </div>
          )}

          {/* Filter Pills */}
          {(!isWindows || winSubTab === 'services') && (
            <div className="flex flex-wrap items-center gap-1 text-[11px]">
              {([
                { key: 'all', label: `All (${serviceCounts.total})` },
                { key: 'running', label: `Running (${serviceCounts.running})` },
                { key: 'failed', label: `Failed (${serviceCounts.failed})`, warn: serviceCounts.failed > 0 },
                { key: 'stopped', label: `Stopped (${serviceCounts.stopped})` },
                ...(!isWindows
                  ? [
                      { key: 'enabled', label: `Enabled (${serviceCounts.enabled})` },
                      { key: 'disabled', label: `Disabled (${serviceCounts.disabled})` },
                    ]
                  : []),
              ] as { key: ServiceFilter; label: string; warn?: boolean }[]).map((p) => (
                <button
                  key={p.key}
                  onClick={() => setServiceFilter(p.key)}
                  className={`rounded-full border px-2.5 py-0.5 transition ${
                    serviceFilter === p.key
                      ? 'bg-indigo-600 text-white border-indigo-500'
                      : p.warn
                        ? 'bg-rose-500/15 text-rose-400 border-rose-500/40 hover:bg-rose-500/25'
                        : 'border-slate-300 dark:border-slate-700 text-slate-500 hover:bg-slate-100 dark:hover:bg-slate-800'
                  }`}
                >
                  {p.label}
                </button>
              ))}
            </div>
          )}

          {isWindows && winSubTab === 'tasks' && (
            <div className="flex flex-wrap items-center gap-1 text-[11px]">
              {([
                { key: 'all', label: `All (${taskCounts.total})` },
                { key: 'ready', label: `Ready (${taskCounts.ready})` },
                { key: 'running', label: `Running (${taskCounts.running})` },
                { key: 'disabled', label: `Disabled (${taskCounts.disabled})` },
                { key: 'failed', label: `Failed Last Run (${taskCounts.failed})`, warn: taskCounts.failed > 0 },
              ] as { key: TaskFilter; label: string; warn?: boolean }[]).map((p) => (
                <button
                  key={p.key}
                  onClick={() => setTaskFilter(p.key)}
                  className={`rounded-full border px-2.5 py-0.5 transition ${
                    taskFilter === p.key
                      ? 'bg-indigo-600 text-white border-indigo-500'
                      : p.warn
                        ? 'bg-rose-500/15 text-rose-400 border-rose-500/40 hover:bg-rose-500/25'
                        : 'border-slate-300 dark:border-slate-700 text-slate-500 hover:bg-slate-100 dark:hover:bg-slate-800'
                  }`}
                >
                  {p.label}
                </button>
              ))}
            </div>
          )}
        </div>

        <div className="flex items-center gap-2">
          <div className="relative">
            <Search className="h-3.5 w-3.5 text-slate-400 absolute left-2.5 top-2" />
            <input
              value={quickFilter}
              onChange={(e) => setQuickFilter(e.target.value)}
              placeholder="Search..."
              className="w-44 rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 pl-8 pr-2.5 py-1.5 text-xs"
            />
          </div>
          <button
            onClick={loadServices}
            disabled={loading}
            title="Refresh snapshot"
            className="inline-flex items-center gap-1 rounded-md border border-slate-300 dark:border-slate-700 px-2.5 py-1.5 text-xs hover:bg-slate-100 dark:hover:bg-slate-800"
          >
            <RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} />
          </button>
          <button
            onClick={handleExport}
            disabled={exporting}
            className="inline-flex items-center gap-1.5 rounded-md bg-emerald-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-emerald-500 disabled:opacity-60"
          >
            <Download className="h-3.5 w-3.5" /> {exporting ? 'Exporting...' : 'Export (.xlsx)'}
          </button>
        </div>
      </div>

      {/* Windows Task History Disabled Banner */}
      {isWindows && winSubTab === 'tasks' && !data.taskHistoryEnabled && (
        <div className="rounded-lg border border-amber-500/40 bg-amber-500/10 px-3 py-2 text-xs text-amber-400 flex items-center gap-2">
          <AlertTriangle className="h-4 w-4 shrink-0" />
          <span>
            Task Scheduler Operational History (<code className="font-mono-metric">Microsoft-Windows-TaskScheduler/Operational</code>) is disabled on this Windows host. Enable it in Event Viewer to record detailed run history entries.
          </span>
        </div>
      )}

      {/* Main Grid */}
      <div className="rounded-lg border border-slate-200 dark:border-slate-800 overflow-hidden" style={{ height: 420 }}>
        {(!isWindows || winSubTab === 'services') ? (
          <AgGridReact<ServiceItem>
            theme={gridTheme}
            rowData={filteredServices}
            columnDefs={serviceCols}
            defaultColDef={defaultColDef}
            quickFilterText={quickFilter}
            pagination={true}
            paginationPageSize={50}
            paginationPageSizeSelector={[25, 50, 100, 200]}
            animateRows={false}
            rowSelection={{ mode: 'singleRow', enableClickSelection: true, checkboxes: false }}
            onRowClicked={(e) => { if (e.data) setSelectedService(e.data); }}
          />
        ) : (
          <AgGridReact<ScheduledTaskItem>
            theme={gridTheme}
            rowData={filteredTasks}
            columnDefs={taskCols}
            defaultColDef={defaultColDef}
            quickFilterText={quickFilter}
            pagination={true}
            paginationPageSize={50}
            paginationPageSizeSelector={[25, 50, 100, 200]}
            animateRows={false}
            rowSelection={{ mode: 'singleRow', enableClickSelection: true, checkboxes: false }}
            onRowClicked={(e) => { if (e.data) setSelectedTask(e.data); }}
          />
        )}
      </div>

      {/* Footer Timestamp */}
      {data.collectedAtUtc && (
        <div className="text-[11px] text-slate-500 font-mono-metric text-right">
          Snapshot collected: {new Date(data.collectedAtUtc).toLocaleString()} (read-only, click any row to inspect details &amp; logs)
        </div>
      )}

      {/* Service Detail & Logs Drawer */}
      {selectedService && (
        <div className="rounded-lg border border-indigo-500/40 bg-white dark:bg-slate-900 p-4 space-y-3">
          <div className="flex flex-wrap items-start justify-between gap-2">
            <div>
              <div className="flex flex-wrap items-center gap-2">
                <ScrollText className="h-4 w-4 text-indigo-400" />
                <h3 className="text-sm font-semibold">{selectedService.displayName}</h3>
                <span className="font-mono-metric text-xs text-slate-400">({selectedService.name})</span>
                <span className={`inline-flex items-center h-5 px-2 rounded-full border text-[10px] font-medium ${statusPillClass(selectedService.status, selectedService.isFailed)}`}>
                  {selectedService.subState ? `${selectedService.status} (${selectedService.subState})` : selectedService.status}
                </span>
              </div>
              <p className="font-mono-metric text-[11px] text-slate-500 mt-1">
                Startup: {selectedService.startupType || '—'}
                {selectedService.pid ? ` · PID: ${selectedService.pid}` : ''}
                {selectedService.memoryBytes ? ` · Mem: ${formatBytes(selectedService.memoryBytes)}` : ''}
                {selectedService.account ? ` · Account: ${selectedService.account}` : ''}
                {selectedService.exitCode != null ? ` · Exit Code: ${selectedService.exitCode}` : ''}
              </p>
            </div>
            <div className="flex items-center gap-2">
              <button
                onClick={handleFetchLatestLogs}
                disabled={isFetchingLogs}
                className="inline-flex items-center gap-1.5 rounded-md bg-indigo-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-indigo-500 disabled:opacity-50"
              >
                {isFetchingLogs ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <RefreshCw className="h-3.5 w-3.5" />}
                {isFetchingLogs ? 'Fetching...' : `Fetch Latest Logs (${isWindows ? 'Event Log' : 'journalctl'})`}
              </button>
              <button
                onClick={() => setSelectedService(null)}
                className="inline-flex items-center gap-1 rounded-md border border-slate-300 dark:border-slate-700 px-2 py-1.5 text-xs hover:bg-slate-100 dark:hover:bg-slate-800"
              >
                <X className="h-3.5 w-3.5" /> Close
              </button>
            </div>
          </div>

          {selectedService.failureReason && (
            <div className="rounded-md border border-rose-500/40 bg-rose-500/10 px-3 py-2 text-xs text-rose-400">
              <strong>Failure / Stopped Reason:</strong> {selectedService.failureReason}
            </div>
          )}

          {fetchedLogs?.status === 'Failed' && fetchedLogs.errorMessage && (
            <div className="rounded-md border border-amber-500/40 bg-amber-500/10 px-3 py-2 text-xs text-amber-400">
              Log fetch failed: {fetchedLogs.errorMessage}
            </div>
          )}

          <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-slate-50 dark:bg-slate-950 p-3 max-h-72 overflow-y-auto space-y-1.5 font-mono-metric text-[11px]">
            {displayedLogLines.length === 0 ? (
              <p className="text-slate-500 font-sans text-xs">
                No recent log lines cached for this service. Click <strong>Fetch Latest Logs</strong> to pull up to 100 read-only entries directly from the host.
              </p>
            ) : (
              displayedLogLines.map((line, i) => (
                <div key={i} className="flex items-start gap-2 border-b border-slate-200/50 dark:border-slate-800/50 pb-1 last:border-b-0">
                  <span className="text-slate-500 shrink-0">{new Date(line.timestampUtc).toLocaleString()}</span>
                  <span className={`inline-flex items-center justify-center w-16 h-4 rounded border text-[9px] font-sans font-medium shrink-0 ${logLevelBadgeClass(line.level)}`}>
                    {line.level}
                  </span>
                  {line.eventId > 0 && <span className="text-slate-400 shrink-0">#{line.eventId}</span>}
                  <span className="break-words whitespace-pre-wrap flex-1">{line.message}</span>
                </div>
              ))
            )}
          </div>
        </div>
      )}

      {/* Scheduled Task Run History Drawer */}
      {selectedTask && (
        <div className="rounded-lg border border-indigo-500/40 bg-white dark:bg-slate-900 p-4 space-y-3">
          <div className="flex flex-wrap items-start justify-between gap-2">
            <div>
              <div className="flex flex-wrap items-center gap-2">
                <CalendarClock className="h-4 w-4 text-indigo-400" />
                <h3 className="text-sm font-semibold">{selectedTask.name}</h3>
                <span className="font-mono-metric text-xs text-slate-400">{selectedTask.path}</span>
                <span className={`inline-flex items-center h-5 px-2 rounded-full border text-[10px] font-medium ${statusPillClass(selectedTask.state, false)}`}>
                  {selectedTask.state}
                </span>
              </div>
              <p className="font-mono-metric text-[11px] text-slate-500 mt-1">
                Last Result: {selectedTask.lastTaskResultText || '—'}
                {selectedTask.author ? ` · Author: ${selectedTask.author}` : ''}
                {selectedTask.actionsSummary ? ` · Action: ${selectedTask.actionsSummary}` : ''}
              </p>
              {selectedTask.description && (
                <p className="text-xs text-slate-400 mt-1">{selectedTask.description}</p>
              )}
            </div>
            <button
              onClick={() => setSelectedTask(null)}
              className="inline-flex items-center gap-1 rounded-md border border-slate-300 dark:border-slate-700 px-2 py-1.5 text-xs hover:bg-slate-100 dark:hover:bg-slate-800"
            >
              <X className="h-3.5 w-3.5" /> Close
            </button>
          </div>

          <div>
            <h4 className="text-[11px] font-semibold uppercase tracking-wider text-slate-500 mb-2">
              Run History ({selectedTask.runHistory.length})
            </h4>
            {selectedTask.runHistory.length === 0 ? (
              <p className="text-xs text-slate-500">
                No Task Scheduler history events found for this task.
              </p>
            ) : (
              <div className="overflow-x-auto rounded-lg border border-slate-200 dark:border-slate-800">
                <table className="w-full text-left text-xs">
                  <thead className="border-b border-slate-200 dark:border-slate-800 text-[11px] uppercase text-slate-500">
                    <tr>
                      <th className="py-1.5 px-3 w-44">Timestamp</th>
                      <th className="py-1.5 px-3 w-20">Event ID</th>
                      <th className="py-1.5 px-3 w-32">Outcome</th>
                      <th className="py-1.5 px-3 w-28">Result</th>
                      <th className="py-1.5 px-3">Message</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-100 dark:divide-slate-800/60 font-mono-metric text-[11px]">
                    {selectedTask.runHistory.map((run, idx) => (
                      <tr key={idx}>
                        <td className="py-1.5 px-3 text-slate-400">{new Date(run.timestampUtc).toLocaleString()}</td>
                        <td className="py-1.5 px-3">{run.eventId}</td>
                        <td className="py-1.5 px-3 font-sans">{run.outcome}</td>
                        <td className="py-1.5 px-3">{run.resultCode || '—'}</td>
                        <td className="py-1.5 px-3 font-sans break-words">{run.message}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        </div>
      )}
    </div>
  );
}
