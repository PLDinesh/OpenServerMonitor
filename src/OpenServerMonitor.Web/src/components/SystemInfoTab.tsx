import { useCallback, useEffect, useMemo, useState } from 'react';
import { AllCommunityModule, ModuleRegistry, themeQuartz, colorSchemeDarkBlue, colorSchemeLight, type ColDef } from 'ag-grid-community';
import { AgGridReact } from 'ag-grid-react';
import { Cpu, Download, Package, RefreshCw, Search, ShieldAlert, CheckCircle2, Clock } from 'lucide-react';
import { apiFetch, getToken } from '../api';
import type { DeployedUpdate, InstalledPackage, PendingUpdate, SystemInfoResponse } from '../types';

ModuleRegistry.registerModules([AllCommunityModule]);

interface SystemInfoTabProps {
  serverId: string;
  darkMode: boolean;
}

type SubTab = 'packages' | 'pending' | 'deployed';

function formatUptime(seconds?: number): string {
  if (!seconds || seconds <= 0) return '—';
  const days = Math.floor(seconds / 86400);
  const hrs = Math.floor((seconds % 86400) / 3600);
  const mins = Math.floor((seconds % 3600) / 60);
  if (days > 0) return `${days}d ${hrs}h ${mins}m`;
  if (hrs > 0) return `${hrs}h ${mins}m`;
  return `${mins}m`;
}

export function SystemInfoTab({ serverId, darkMode }: SystemInfoTabProps) {
  const [info, setInfo] = useState<SystemInfoResponse | null>(null);
  const [loading, setLoading] = useState(false);
  const [subTab, setSubTab] = useState<SubTab>('packages');
  const [quickFilter, setQuickFilter] = useState('');
  const [exporting, setExporting] = useState(false);

  const loadInfo = useCallback(async () => {
    setLoading(true);
    try {
      const data = await apiFetch<SystemInfoResponse>(`/api/v1/servers/${serverId}/system-info`);
      setInfo(data);
    } catch {
      // ignore transient error
    } finally {
      setLoading(false);
    }
  }, [serverId]);

  useEffect(() => {
    loadInfo();
  }, [loadInfo]);

  async function handleExport() {
    setExporting(true);
    try {
      const token = getToken();
      const resp = await fetch(`/api/v1/servers/${serverId}/system-info/export`, {
        headers: token ? { Authorization: `Bearer ${token}` } : {},
      });
      if (!resp.ok) return;
      const blob = await resp.blob();
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = `system-info-${serverId.slice(0, 8)}.xlsx`;
      a.click();
    } finally {
      setExporting(false);
    }
  }

  const gridTheme = useMemo(
    () => themeQuartz.withPart(darkMode ? colorSchemeDarkBlue : colorSchemeLight),
    [darkMode]
  );

  const packageCols = useMemo<ColDef<InstalledPackage>[]>(
    () => [
      { field: 'name', headerName: 'Package / Application', flex: 2, minWidth: 220, filter: true },
      { field: 'version', headerName: 'Version', flex: 1, minWidth: 150, filter: true },
      { field: 'publisherOrArch', headerName: 'Publisher / Arch', flex: 1, minWidth: 150, filter: true },
      { field: 'installDate', headerName: 'Install Date', width: 130, filter: true },
    ],
    []
  );

  const pendingCols = useMemo<ColDef<PendingUpdate>[]>(
    () => [
      { field: 'name', headerName: 'Update / Package', flex: 2, minWidth: 260, filter: true },
      { field: 'currentVersion', headerName: 'Current Version', width: 160, filter: true },
      { field: 'availableVersion', headerName: 'Available Version', width: 160, filter: true },
      { field: 'categoryOrRepo', headerName: 'Category / Repo', width: 180, filter: true },
      {
        field: 'isSecurity',
        headerName: 'Security',
        width: 110,
        filter: true,
        cellRenderer: (p: { value: boolean }) => (
          <div className="flex items-center h-full">
            <span
              className={`inline-flex items-center justify-center w-[64px] h-5 leading-none rounded-full border text-[10px] font-medium ${
                p.value
                  ? 'bg-rose-500/20 text-rose-400 border-rose-500/40'
                  : 'bg-slate-700/40 text-slate-400 border-slate-600'
              }`}
            >
              {p.value ? 'Security' : 'Standard'}
            </span>
          </div>
        ),
      },
    ],
    []
  );

  const deployedCols = useMemo<ColDef<DeployedUpdate>[]>(
    () => [
      { field: 'hotFixId', headerName: 'HotFix / KB', width: 140, filter: true },
      { field: 'description', headerName: 'Description', flex: 2, minWidth: 220, filter: true },
      { field: 'installedOn', headerName: 'Installed On', width: 140, filter: true },
      { field: 'installedBy', headerName: 'Installed By', flex: 1, minWidth: 160, filter: true },
    ],
    []
  );

  const defaultColDef = useMemo<ColDef>(() => ({ sortable: true, resizable: true }), []);

  if (!info || !info.available) {
    return (
      <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-8 text-center space-y-3">
        <Cpu className="h-8 w-8 text-slate-500 mx-auto" />
        <p className="text-sm font-medium">System inventory not collected yet</p>
        <p className="text-xs text-slate-500">
          The agent collects hardware, OS/kernel, installed packages, and cached update status on startup and every 6 hours.
        </p>
        <button
          onClick={loadInfo}
          className="inline-flex items-center gap-1.5 rounded-md border border-slate-300 dark:border-slate-700 px-3 py-1.5 text-xs hover:bg-slate-100 dark:hover:bg-slate-800"
        >
          <RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} /> Check Again
        </button>
      </div>
    );
  }

  const packages = info.installedPackages ?? [];
  const pending = info.pendingUpdates ?? [];
  const deployed = info.deployedUpdates ?? [];

  return (
    <div className="space-y-4">
      {/* Hardware & OS Summary Cards */}
      <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-4 gap-3 text-xs">
        <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-3.5">
          <div className="text-[11px] uppercase tracking-wider text-slate-500">CPU</div>
          <div className="font-medium mt-1 truncate" title={info.cpuModel}>{info.cpuModel || 'Unknown'}</div>
          <div className="font-mono-metric text-[11px] text-slate-400 mt-0.5">
            {info.logicalCores ?? 0} logical cores · {info.architecture}
          </div>
        </div>
        <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-3.5">
          <div className="text-[11px] uppercase tracking-wider text-slate-500">Operating System</div>
          <div className="font-medium mt-1 truncate" title={info.osName}>{info.osName}</div>
          <div className="font-mono-metric text-[11px] text-slate-400 mt-0.5">Build / Ver: {info.osVersion}</div>
        </div>
        <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-3.5">
          <div className="text-[11px] uppercase tracking-wider text-slate-500">Kernel & Package Mgr</div>
          <div className="font-mono-metric font-medium mt-1 truncate">{info.kernelVersion || '—'}</div>
          <div className="font-mono-metric text-[11px] text-slate-400 mt-0.5">{info.packageManager || '—'}</div>
        </div>
        <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-3.5">
          <div className="text-[11px] uppercase tracking-wider text-slate-500 flex items-center gap-1">
            <Clock className="h-3 w-3" /> Uptime & Snapshot
          </div>
          <div className="font-mono-metric font-medium mt-1">{formatUptime(info.uptimeSeconds)}</div>
          <div className="font-mono-metric text-[10px] text-slate-400 mt-0.5">
            {info.collectedAtUtc ? new Date(info.collectedAtUtc).toLocaleString() : '—'}
          </div>
        </div>
      </div>

      {/* Sub-Tabs & Toolbar */}
      <div className="flex flex-wrap items-center justify-between gap-2.5 rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-3">
        <div className="flex flex-wrap items-center gap-1.5">
          <button
            onClick={() => setSubTab('packages')}
            className={`inline-flex items-center gap-1.5 rounded-md px-3 py-1.5 text-xs font-medium transition ${
              subTab === 'packages' ? 'bg-indigo-600 text-white' : 'text-slate-500 hover:bg-slate-100 dark:hover:bg-slate-800'
            }`}
          >
            <Package className="h-3.5 w-3.5" /> Installed ({packages.length})
          </button>
          <button
            onClick={() => setSubTab('pending')}
            className={`inline-flex items-center gap-1.5 rounded-md px-3 py-1.5 text-xs font-medium transition ${
              subTab === 'pending'
                ? 'bg-amber-600 text-white'
                : pending.length > 0
                  ? 'text-amber-400 bg-amber-500/10 hover:bg-amber-500/20'
                  : 'text-slate-500 hover:bg-slate-100 dark:hover:bg-slate-800'
            }`}
          >
            <ShieldAlert className="h-3.5 w-3.5" /> Pending Updates ({pending.length})
          </button>
          {(deployed.length > 0 || info.packageManager === 'windows-registry') && (
            <button
              onClick={() => setSubTab('deployed')}
              className={`inline-flex items-center gap-1.5 rounded-md px-3 py-1.5 text-xs font-medium transition ${
                subTab === 'deployed' ? 'bg-emerald-600 text-white' : 'text-slate-500 hover:bg-slate-100 dark:hover:bg-slate-800'
              }`}
            >
              <CheckCircle2 className="h-3.5 w-3.5" /> Deployed Updates ({deployed.length})
            </button>
          )}
        </div>

        <div className="flex items-center gap-2">
          <div className="relative">
            <Search className="h-3.5 w-3.5 text-slate-400 absolute left-2.5 top-2" />
            <input
              value={quickFilter}
              onChange={(e) => setQuickFilter(e.target.value)}
              placeholder="Search inventory..."
              className="w-52 rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 pl-8 pr-2.5 py-1.5 text-xs"
            />
          </div>
          <button
            onClick={loadInfo}
            disabled={loading}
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

      {/* AG Grid */}
      <div className="rounded-lg border border-slate-200 dark:border-slate-800 overflow-hidden" style={{ height: 460 }}>
        {subTab === 'packages' && (
          <AgGridReact<InstalledPackage>
            theme={gridTheme}
            rowData={packages}
            columnDefs={packageCols}
            defaultColDef={defaultColDef}
            quickFilterText={quickFilter}
            pagination={true}
            paginationPageSize={50}
            paginationPageSizeSelector={[25, 50, 100, 200]}
            animateRows={false}
          />
        )}
        {subTab === 'pending' && (
          <AgGridReact<PendingUpdate>
            theme={gridTheme}
            rowData={pending}
            columnDefs={pendingCols}
            defaultColDef={defaultColDef}
            quickFilterText={quickFilter}
            pagination={true}
            paginationPageSize={50}
            animateRows={false}
            overlayNoRowsTemplate="<span>No pending updates found in the local cache.</span>"
          />
        )}
        {subTab === 'deployed' && (
          <AgGridReact<DeployedUpdate>
            theme={gridTheme}
            rowData={deployed}
            columnDefs={deployedCols}
            defaultColDef={defaultColDef}
            quickFilterText={quickFilter}
            pagination={true}
            paginationPageSize={50}
            animateRows={false}
            overlayNoRowsTemplate="<span>No deployed HotFix updates reported.</span>"
          />
        )}
      </div>
    </div>
  );
}
