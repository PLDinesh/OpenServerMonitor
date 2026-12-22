import { useCallback, useEffect, useMemo, useState } from 'react';
import { AllCommunityModule, ModuleRegistry, themeQuartz, colorSchemeDarkBlue, colorSchemeLight, type ColDef } from 'ag-grid-community';
import { AgGridReact } from 'ag-grid-react';
import { Download, RefreshCw, Search, WrapText, X } from 'lucide-react';
import { apiFetch, getToken } from '../api';
import type { SystemLogEntry } from '../types';

ModuleRegistry.registerModules([AllCommunityModule]);

interface SystemLogsTabProps {
  serverId: string;
  rangeMinutes: number;
  darkMode: boolean;
}

const LEVELS = ['All', 'Critical', 'Error', 'Warning', 'Information'] as const;

export function SystemLogsTab({ serverId, rangeMinutes, darkMode }: SystemLogsTabProps) {
  const [rows, setRows] = useState<SystemLogEntry[]>([]);
  const [loading, setLoading] = useState(false);
  const [level, setLevel] = useState<(typeof LEVELS)[number]>('All');
  const [channelFilter, setChannelFilter] = useState('');
  const [search, setSearch] = useState('');
  const [selected, setSelected] = useState<SystemLogEntry | null>(null);
  const [exporting, setExporting] = useState(false);
  const [wrapText, setWrapText] = useState(false);

  const buildQueryString = useCallback(() => {
    const to = new Date();
    const from = new Date(to.getTime() - rangeMinutes * 60_000);
    const params = new URLSearchParams({
      from: from.toISOString(),
      to: to.toISOString(),
    });
    if (level !== 'All') params.set('level', level);
    if (channelFilter.trim()) params.set('channel', channelFilter.trim());
    if (search.trim()) params.set('q', search.trim());
    return params.toString();
  }, [rangeMinutes, level, channelFilter, search]);

  const loadLogs = useCallback(async () => {
    setLoading(true);
    try {
      const qs = buildQueryString();
      const data = await apiFetch<SystemLogEntry[]>(`/api/v1/servers/${serverId}/metrics/logs?${qs}&limit=500`);
      setRows(data);
    } catch {
      // ignore transient errors
    } finally {
      setLoading(false);
    }
  }, [serverId, buildQueryString]);

  useEffect(() => {
    loadLogs();
  }, [loadLogs]);

  async function handleExportExcel() {
    setExporting(true);
    try {
      const qs = buildQueryString();
      const token = getToken();
      const resp = await fetch(`/api/v1/servers/${serverId}/metrics/logs/export?${qs}`, {
        headers: token ? { Authorization: `Bearer ${token}` } : {},
      });
      if (!resp.ok) return;
      const blob = await resp.blob();
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = `system-logs-${serverId.slice(0, 8)}-${level.toLowerCase()}.xlsx`;
      a.click();
    } finally {
      setExporting(false);
    }
  }

  const gridTheme = useMemo(
    () => themeQuartz.withPart(darkMode ? colorSchemeDarkBlue : colorSchemeLight),
    [darkMode]
  );

  const columnDefs = useMemo<ColDef<SystemLogEntry>[]>(
    () => [
      {
        field: 'recordedAtUtc',
        headerName: 'Timestamp',
        width: 195,
        filter: true,
        valueFormatter: (p) => (p.value ? new Date(p.value).toLocaleString() : ''),
      },
      {
        field: 'level',
        headerName: 'Level',
        width: 112,
        filter: true,
        cellRenderer: (p: { value: string }) => {
          const v = p.value;
          const label = v === 'Information' ? 'Info' : v;
          const cls =
            v === 'Critical'
              ? 'bg-rose-500/20 text-rose-400 border-rose-500/40'
              : v === 'Error'
                ? 'bg-orange-500/20 text-orange-400 border-orange-500/40'
                : v === 'Warning'
                  ? 'bg-amber-500/20 text-amber-400 border-amber-500/40'
                  : 'bg-sky-500/20 text-sky-400 border-sky-500/40';
          return (
            <div className="flex items-center h-full">
              <span className={`inline-flex items-center justify-center w-[74px] h-5 leading-none rounded-full border text-[11px] font-medium ${cls}`}>
                {label}
              </span>
            </div>
          );
        },
      },
      { field: 'channel', headerName: 'Channel', width: 120, filter: true },
      { field: 'source', headerName: 'Source / Unit', width: 190, filter: true },
      { field: 'eventId', headerName: 'Event ID', width: 105, filter: 'agNumberColumnFilter' },
      {
        field: 'message',
        headerName: 'Message',
        flex: 1,
        minWidth: 280,
        filter: true,
        tooltipField: 'message',
        wrapText,
        autoHeight: wrapText,
        cellStyle: wrapText
          ? { whiteSpace: 'pre-wrap', lineHeight: '1.45', paddingTop: '8px', paddingBottom: '8px', wordBreak: 'break-word' }
          : undefined,
      },
    ],
    [wrapText]
  );

  const defaultColDef = useMemo<ColDef>(
    () => ({
      sortable: true,
      resizable: true,
      floatingFilter: false,
    }),
    []
  );

  return (
    <div className="space-y-3">
      {/* Filter Toolbar */}
      <div className="flex flex-wrap items-center justify-between gap-2.5 rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-3">
        <div className="flex flex-wrap items-center gap-2">
          <div className="flex items-center gap-1 rounded-md bg-slate-100 dark:bg-slate-950 p-0.5">
            {LEVELS.map((lvl) => (
              <button
                key={lvl}
                onClick={() => setLevel(lvl)}
                className={`rounded px-2.5 py-1 text-[11px] font-medium transition ${
                  level === lvl
                    ? 'bg-indigo-600 text-white'
                    : 'text-slate-500 hover:text-slate-900 dark:hover:text-slate-200'
                }`}
              >
                {lvl === 'Information' ? 'Info' : lvl}
              </button>
            ))}
          </div>

          <input
            value={channelFilter}
            onChange={(e) => setChannelFilter(e.target.value)}
            placeholder="Channel (e.g. System, journald)"
            className="w-44 rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-2.5 py-1.5 text-xs"
          />

          <div className="relative">
            <Search className="h-3.5 w-3.5 text-slate-400 absolute left-2.5 top-2" />
            <input
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              placeholder="Search message or source..."
              className="w-56 rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 pl-8 pr-2.5 py-1.5 text-xs"
            />
          </div>
        </div>

        <div className="flex items-center gap-2">
          <span className="font-mono-metric text-[11px] text-slate-500">{rows.length} entries</span>
          <button
            onClick={() => setWrapText((w) => !w)}
            title="Wrap long log messages inside grid rows"
            className={`inline-flex items-center gap-1 rounded-md border px-2.5 py-1.5 text-xs transition ${
              wrapText
                ? 'border-indigo-500 bg-indigo-500/15 text-indigo-400 font-medium'
                : 'border-slate-300 dark:border-slate-700 hover:bg-slate-100 dark:hover:bg-slate-800'
            }`}
          >
            <WrapText className="h-3.5 w-3.5" /> Wrap Text
          </button>
          <button
            onClick={loadLogs}
            disabled={loading}
            className="inline-flex items-center gap-1 rounded-md border border-slate-300 dark:border-slate-700 px-2.5 py-1.5 text-xs hover:bg-slate-100 dark:hover:bg-slate-800 disabled:opacity-50"
          >
            <RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} /> Refresh
          </button>
          <button
            onClick={handleExportExcel}
            disabled={exporting}
            className="inline-flex items-center gap-1.5 rounded-md bg-emerald-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-emerald-500 disabled:opacity-60"
          >
            <Download className="h-3.5 w-3.5" /> {exporting ? 'Exporting...' : 'Export Filtered (.xlsx)'}
          </button>
        </div>
      </div>

      {/* AG Grid Community Table */}
      <div className="rounded-lg border border-slate-200 dark:border-slate-800 overflow-hidden" style={{ height: 460 }}>
        <AgGridReact<SystemLogEntry>
          key={wrapText ? 'wrap' : 'nowrap'}
          theme={gridTheme}
          rowData={rows}
          columnDefs={columnDefs}
          defaultColDef={defaultColDef}
          pagination={true}
          paginationPageSize={50}
          paginationPageSizeSelector={[25, 50, 100, 200]}
          animateRows={false}
          rowSelection={{ mode: 'singleRow', enableClickSelection: true, checkboxes: false }}
          onRowClicked={(e) => setSelected(e.data ?? null)}
          overlayNoRowsTemplate="<span>No system logs found for the selected time range and filters.</span>"
        />
      </div>

      {/* Selected Log Detail Panel */}
      {selected && (
        <div className="rounded-lg border border-slate-200 dark:border-slate-700 bg-white dark:bg-slate-900 p-4 space-y-2 text-xs">
          <div className="flex items-center justify-between">
            <div className="font-semibold">
              {selected.level} · {selected.channel} · {selected.source || 'Unknown Source'}
              {selected.eventId > 0 && <span className="ml-2 font-mono-metric text-slate-400">Event ID {selected.eventId}</span>}
            </div>
            <button onClick={() => setSelected(null)} className="text-slate-400 hover:text-slate-200">
              <X className="h-4 w-4" />
            </button>
          </div>
          <div className="font-mono-metric text-[11px] text-slate-500">{new Date(selected.recordedAtUtc).toISOString()}</div>
          <pre className="rounded-md bg-slate-100 dark:bg-slate-950 p-3 font-mono-metric text-[11px] whitespace-pre-wrap break-words max-h-60 overflow-y-auto">
            {selected.message}
          </pre>
        </div>
      )}
    </div>
  );
}
