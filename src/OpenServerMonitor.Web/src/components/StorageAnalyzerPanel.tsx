import { useCallback, useEffect, useMemo, useState } from 'react';
import {
  ChevronRight,
  Copy,
  Check,
  Download,
  File as FileIcon,
  Folder,
  FolderSearch,
  Loader2,
  RefreshCw,
  Search,
  X,
} from 'lucide-react';
import { apiFetch, getToken } from '../api';
import { EChartBox } from './EChartBox';
import {
  formatBytes,
  type DiskAnalysisDetail,
  type DiskAnalysisResponse,
  type StorageNode,
} from '../types';

const EXT_COLORS = [
  '#6366f1', // Indigo
  '#0ea5e9', // Sky
  '#10b981', // Emerald
  '#f59e0b', // Amber
  '#f43f5e', // Rose
  '#8b5cf6', // Violet
  '#06b6d4', // Cyan
  '#84cc16', // Lime
  '#f97316', // Orange
  '#ec4899', // Pink
  '#14b8a6', // Teal
  '#eab308', // Yellow
];

function getExtColor(ext: string, index: number): string {
  if (index < EXT_COLORS.length) return EXT_COLORS[index];
  let hash = index;
  for (let i = 0; i < ext.length; i++) hash = (hash * 31 + ext.charCodeAt(i)) >>> 0;
  return `hsl(${Math.round(((hash + index) * 137.508) % 360)}, 68%, 55%)`;
}

function statusBadgeClass(status: string): string {
  switch (status) {
    case 'Completed':
      return 'bg-emerald-500/15 text-emerald-400 border-emerald-500/30';
    case 'Pending':
    case 'Running':
      return 'bg-indigo-500/15 text-indigo-400 border-indigo-500/30';
    case 'Failed':
      return 'bg-rose-500/15 text-rose-400 border-rose-500/30';
    default:
      return 'bg-slate-500/15 text-slate-400 border-slate-500/30';
  }
}

interface TreemapDatum {
  name: string;
  value: number;
  path: string;
  fileCount: number;
  isDirectory: boolean;
  children?: TreemapDatum[];
}

function toTreemapData(node: StorageNode): TreemapDatum {
  const children = node.children && node.children.length > 0
    ? node.children.filter((c) => c.sizeBytes > 0).map(toTreemapData)
    : undefined;
  return {
    name: node.name,
    value: node.sizeBytes,
    path: node.path,
    fileCount: node.fileCount,
    isDirectory: node.isDirectory,
    children,
  };
}

interface StorageAnalyzerPanelProps {
  serverId: string;
  mountPoint: string;
  availableMounts: string[];
  canAnalyze: boolean;
  darkMode: boolean;
  onSelectMount: (mp: string) => void;
  onClose: () => void;
}

type SubTab = 'treemap' | 'folders' | 'largest';

export function StorageAnalyzerPanel({
  serverId,
  mountPoint,
  availableMounts,
  canAnalyze,
  darkMode,
  onSelectMount,
  onClose,
}: StorageAnalyzerPanelProps) {
  const [detail, setDetail] = useState<DiskAnalysisDetail | null>(null);
  const [loading, setLoading] = useState(false);
  const [triggering, setTriggering] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [subTab, setSubTab] = useState<SubTab>('treemap');
  const [fileQuery, setFileQuery] = useState('');
  const [copiedPath, setCopiedPath] = useState<string | null>(null);
  const [folderTrail, setFolderTrail] = useState<StorageNode[]>([]);
  const [exporting, setExporting] = useState(false);

  const loadAnalysis = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const resp = await apiFetch<DiskAnalysisResponse>(
        `/api/v1/servers/${serverId}/disk-analysis?mountPoint=${encodeURIComponent(mountPoint)}`
      );
      setDetail(resp.detail ?? null);
      if (resp.detail?.rootNode) {
        setFolderTrail((prev) => {
          if (prev.length > 0 && prev[0].path === resp.detail?.rootNode?.path) return prev;
          return [resp.detail!.rootNode!];
        });
      } else {
        setFolderTrail([]);
      }
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Failed to load storage analysis.');
    } finally {
      setLoading(false);
    }
  }, [serverId, mountPoint]);

  useEffect(() => {
    setFolderTrail([]);
    loadAnalysis();
  }, [loadAnalysis]);

  // Poll every 3 seconds while scan is Pending or Running
  useEffect(() => {
    if (!detail || (detail.status !== 'Pending' && detail.status !== 'Running')) return;
    const id = window.setInterval(loadAnalysis, 3_000);
    return () => window.clearInterval(id);
  }, [detail, loadAnalysis]);

  async function handleTriggerScan() {
    if (!canAnalyze) return;
    setTriggering(true);
    setError(null);
    try {
      await apiFetch(`/api/v1/servers/${serverId}/disk-analysis`, {
        method: 'POST',
        body: JSON.stringify({ mountPoint, maxDepth: 4 }),
      });
      await loadAnalysis();
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Failed to queue storage scan.');
    } finally {
      setTriggering(false);
    }
  }

  async function handleExport() {
    setExporting(true);
    try {
      const token = getToken();
      const resp = await fetch(
        `/api/v1/servers/${serverId}/disk-analysis/export?mountPoint=${encodeURIComponent(mountPoint)}`,
        { headers: token ? { Authorization: `Bearer ${token}` } : {} }
      );
      if (!resp.ok) return;
      const blob = await resp.blob();
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = `disk-analysis-${mountPoint.replace(/[^a-zA-Z0-9]/g, '-')}.xlsx`;
      a.click();
    } finally {
      setExporting(false);
    }
  }

  function handleCopyPath(fullPath: string) {
    navigator.clipboard?.writeText(fullPath).catch(() => {});
    setCopiedPath(fullPath);
    window.setTimeout(() => setCopiedPath(null), 1500);
  }

  const treemapOption = useMemo(() => {
    if (!detail?.rootNode) return null;
    const rootData = toTreemapData(detail.rootNode);
    const totalBytes = Math.max(1, detail.totalScannedBytes);

    return {
      tooltip: {
        formatter: (raw: unknown) => {
          const info = raw as { data?: TreemapDatum; value?: number; name?: string };
          const d = info?.data;
          const size = info?.value ?? d?.value ?? 0;
          const pct = ((size / totalBytes) * 100).toFixed(1);
          const safeName = (d?.path || info?.name || '').replace(/</g, '&lt;').replace(/>/g, '&gt;');
          const filesLine = d?.isDirectory ? `Files: ${d.fileCount.toLocaleString()}<br/>` : '';
          return `<div style="font-size:12px;">
            <div style="font-weight:600;margin-bottom:2px;">${safeName}</div>
            Size: <b>${formatBytes(size)}</b> (${pct}%)<br/>
            ${filesLine}
          </div>`;
        },
      },
      series: [
        {
          name: mountPoint,
          type: 'treemap' as const,
          visibleMin: 300,
          roam: false,
          nodeClick: 'zoomToNode' as const,
          leafDepth: 2,
          color: EXT_COLORS,
          breadcrumb: {
            show: true,
            height: 24,
            bottom: 4,
            itemStyle: {
              color: darkMode ? '#1e293b' : '#e2e8f0',
              borderColor: darkMode ? '#334155' : '#cbd5e1',
              textStyle: { color: darkMode ? '#e2e8f0' : '#0f172a', fontSize: 11 },
            },
          },
          label: {
            show: true,
            formatter: (raw: unknown) => {
              const params = raw as { name?: string; value?: number };
              return `${params.name ?? ''}\n${formatBytes(Number(params.value ?? 0))}`;
            },
            fontSize: 11,
          },
          upperLabel: {
            show: true,
            height: 20,
            color: darkMode ? '#f1f5f9' : '#0f172a',
            fontSize: 11,
          },
          itemStyle: {
            borderColor: darkMode ? '#0f172a' : '#ffffff',
            borderWidth: 1,
            gapWidth: 1,
          },
          levels: [
            {
              itemStyle: { borderWidth: 2, borderColor: darkMode ? '#0f172a' : '#ffffff', gapWidth: 2 },
            },
            {
              colorSaturation: [0.35, 0.65],
              itemStyle: { borderColorSaturation: 0.6, borderWidth: 1, gapWidth: 1 },
            },
          ],
          data: rootData.children && rootData.children.length > 0 ? rootData.children : [rootData],
        },
      ],
    };
  }, [detail, mountPoint, darkMode]);

  const currentFolder = folderTrail.length > 0 ? folderTrail[folderTrail.length - 1] : detail?.rootNode ?? null;
  const filteredLargest = useMemo(() => {
    const q = fileQuery.trim().toLowerCase();
    const list = detail?.largestFiles ?? [];
    if (!q) return list;
    return list.filter(
      (f) => f.fullPath.toLowerCase().includes(q) || f.extension.toLowerCase().includes(q)
    );
  }, [detail, fileQuery]);

  const isScanning = detail?.status === 'Pending' || detail?.status === 'Running';

  return (
    <div className="rounded-lg border border-indigo-500/40 bg-white dark:bg-slate-900 p-4 space-y-4">
      {/* Header */}
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex flex-wrap items-center gap-2.5">
          <FolderSearch className="h-4 w-4 text-indigo-400" />
          <h3 className="text-sm font-semibold">Storage Space Analyzer</h3>
          <select
            value={mountPoint}
            onChange={(e) => onSelectMount(e.target.value)}
            className="font-mono-metric rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-2 py-1 text-xs"
          >
            {availableMounts.map((mp) => (
              <option key={mp} value={mp}>{mp}</option>
            ))}
          </select>
          {detail && (
            <span className={`inline-flex items-center gap-1 rounded-full border px-2 py-0.5 text-[11px] font-medium ${statusBadgeClass(detail.status)}`}>
              {isScanning && <Loader2 className="h-3 w-3 animate-spin" />}
              {detail.status === 'Running' ? 'Scanning...' : detail.status}
              {detail.isPartial ? ' (Partial)' : ''}
            </span>
          )}
        </div>

        <div className="flex items-center gap-2">
          {canAnalyze && (
            <button
              onClick={handleTriggerScan}
              disabled={triggering || isScanning}
              className="inline-flex items-center gap-1.5 rounded-md bg-indigo-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-indigo-500 disabled:opacity-50"
            >
              {triggering || isScanning ? (
                <Loader2 className="h-3.5 w-3.5 animate-spin" />
              ) : (
                <RefreshCw className="h-3.5 w-3.5" />
              )}
              {detail ? 'Rescan' : 'Analyze Space'}
            </button>
          )}
          {detail?.status === 'Completed' && (
            <button
              onClick={handleExport}
              disabled={exporting}
              className="inline-flex items-center gap-1.5 rounded-md bg-emerald-600 px-3 py-1.5 text-xs font-medium text-white hover:bg-emerald-500 disabled:opacity-50"
            >
              <Download className="h-3.5 w-3.5" /> {exporting ? 'Exporting...' : 'Export (.xlsx)'}
            </button>
          )}
          <button
            onClick={onClose}
            className="inline-flex items-center gap-1 rounded-md border border-slate-300 dark:border-slate-700 px-2 py-1.5 text-xs hover:bg-slate-100 dark:hover:bg-slate-800"
          >
            <X className="h-3.5 w-3.5" /> Close
          </button>
        </div>
      </div>

      {error && (
        <div className="rounded-md border border-rose-500/40 bg-rose-500/10 px-3 py-2 text-xs text-rose-400">
          {error}
        </div>
      )}

      {/* Empty / Loading / In-Progress States */}
      {!detail && !loading && (
        <div className="rounded-lg border border-dashed border-slate-300 dark:border-slate-700 p-8 text-center space-y-2">
          <FolderSearch className="h-8 w-8 text-slate-500 mx-auto" />
          <p className="text-sm font-medium">No space analysis cached for {mountPoint}</p>
          <p className="text-xs text-slate-500">
            {canAnalyze
              ? 'Click Analyze Space to run a strictly read-only, on-demand WinDirStat-style scan on this volume.'
              : 'An Admin or PowerUser can trigger an on-demand space scan for this volume.'}
          </p>
          {canAnalyze && (
            <button
              onClick={handleTriggerScan}
              disabled={triggering}
              className="mt-2 inline-flex items-center gap-1.5 rounded-md bg-indigo-600 px-3.5 py-2 text-xs font-medium text-white hover:bg-indigo-500 disabled:opacity-50"
            >
              <FolderSearch className="h-3.5 w-3.5" /> Analyze Space Now
            </button>
          )}
        </div>
      )}

      {detail && isScanning && (
        <div className="rounded-lg border border-indigo-500/30 bg-indigo-500/5 p-6 text-center space-y-2">
          <Loader2 className="h-6 w-6 text-indigo-400 animate-spin mx-auto" />
          <p className="text-sm font-medium">
            {detail.status === 'Pending'
              ? `Queued read-only scan for ${mountPoint} — waiting for agent check-in...`
              : `Scanning ${mountPoint} on the server (read-only)...`}
          </p>
          <p className="text-xs text-slate-500">
            Large volumes can take 10–120 seconds. This panel updates automatically every 3 seconds.
          </p>
        </div>
      )}

      {detail && detail.status === 'Failed' && (
        <div className="rounded-lg border border-rose-500/40 bg-rose-500/10 p-4 text-xs text-rose-400">
          Scan failed: {detail.errorMessage || 'Unknown error'}
        </div>
      )}

      {/* Completed Results */}
      {detail && detail.status === 'Completed' && (
        <div className="space-y-4">
          {/* Summary Strip */}
          <div className="grid grid-cols-2 sm:grid-cols-3 lg:grid-cols-6 gap-2 font-mono-metric text-xs">
            <div className="rounded bg-slate-100 dark:bg-slate-800/70 p-2.5">
              <div className="font-sans text-[10px] uppercase text-slate-500">Scanned Size</div>
              <div className="font-semibold text-sm mt-0.5">{formatBytes(detail.totalScannedBytes)}</div>
            </div>
            <div className="rounded bg-slate-100 dark:bg-slate-800/70 p-2.5">
              <div className="font-sans text-[10px] uppercase text-slate-500">Files</div>
              <div className="font-semibold text-sm mt-0.5">{detail.totalFiles.toLocaleString()}</div>
            </div>
            <div className="rounded bg-slate-100 dark:bg-slate-800/70 p-2.5">
              <div className="font-sans text-[10px] uppercase text-slate-500">Folders</div>
              <div className="font-semibold text-sm mt-0.5">{detail.totalDirectories.toLocaleString()}</div>
            </div>
            <div className="rounded bg-slate-100 dark:bg-slate-800/70 p-2.5">
              <div className="font-sans text-[10px] uppercase text-slate-500">Skipped</div>
              <div className="font-semibold text-sm mt-0.5">{detail.skippedDirectories.toLocaleString()}</div>
            </div>
            <div className="rounded bg-slate-100 dark:bg-slate-800/70 p-2.5">
              <div className="font-sans text-[10px] uppercase text-slate-500">Duration</div>
              <div className="font-semibold text-sm mt-0.5">{(detail.durationMs / 1000).toFixed(1)}s</div>
            </div>
            <div className="rounded bg-slate-100 dark:bg-slate-800/70 p-2.5">
              <div className="font-sans text-[10px] uppercase text-slate-500">Scanned At</div>
              <div className="text-[11px] mt-1 truncate" title={detail.completedAtUtc ?? ''}>
                {detail.completedAtUtc ? new Date(detail.completedAtUtc).toLocaleString() : '—'}
              </div>
            </div>
          </div>

          {/* Sub-Tabs */}
          <div className="flex flex-wrap gap-1 border-b border-slate-200 dark:border-slate-800">
            {([
              { key: 'treemap', label: 'Treemap & File Types' },
              { key: 'folders', label: 'Folder Breakdown' },
              { key: 'largest', label: `Top ${detail.largestFiles.length} Largest Files` },
            ] as const).map((t) => (
              <button
                key={t.key}
                onClick={() => setSubTab(t.key)}
                className={`px-3 py-1.5 text-xs font-medium border-b-2 transition ${
                  subTab === t.key
                    ? 'border-indigo-500 text-indigo-500 dark:text-indigo-400'
                    : 'border-transparent text-slate-500 hover:text-slate-900 dark:hover:text-slate-200'
                }`}
              >
                {t.label}
              </button>
            ))}
          </div>

          {/* Treemap + Extensions */}
          {subTab === 'treemap' && (
            <div className="grid grid-cols-1 lg:grid-cols-3 gap-4">
              <div className="lg:col-span-2 rounded-lg border border-slate-200 dark:border-slate-800 p-2">
                <div className="flex items-center justify-between px-1 pb-1 text-[11px] text-slate-500">
                  <span>Click any block to zoom in · use breadcrumb bar below to zoom back out</span>
                </div>
                {treemapOption && <EChartBox option={treemapOption} height={420} />}
              </div>

              <div className="rounded-lg border border-slate-200 dark:border-slate-800 p-3 space-y-2 max-h-[456px] overflow-y-auto">
                <h4 className="text-xs font-semibold uppercase tracking-wider text-slate-500">
                  Top File Types
                </h4>
                {detail.topExtensions.length === 0 ? (
                  <p className="text-xs text-slate-500">No file extension statistics reported.</p>
                ) : (
                  <div className="space-y-2">
                    {detail.topExtensions.map((ext, idx) => {
                      const color = getExtColor(ext.extension, idx);
                      return (
                        <div key={ext.extension} className="space-y-1 text-xs">
                          <div className="flex items-center justify-between gap-2">
                            <div className="flex items-center gap-2 min-w-0">
                              <span
                                className="h-2.5 w-2.5 rounded-sm shrink-0"
                                style={{ backgroundColor: color }}
                              />
                              <span className="font-mono-metric font-medium truncate">{ext.extension}</span>
                              <span className="text-[10px] text-slate-500 shrink-0">
                                {ext.fileCount.toLocaleString()} files
                              </span>
                            </div>
                            <span className="font-mono-metric text-[11px] shrink-0">
                              {formatBytes(ext.totalBytes)} ({ext.percentOfScanned.toFixed(1)}%)
                            </span>
                          </div>
                          <div className="h-1.5 rounded bg-slate-200 dark:bg-slate-800 overflow-hidden">
                            <div
                              className="h-full rounded"
                              style={{ width: `${Math.min(100, Math.max(0.5, ext.percentOfScanned))}%`, backgroundColor: color }}
                            />
                          </div>
                        </div>
                      );
                    })}
                  </div>
                )}
              </div>
            </div>
          )}

          {/* Folder Breakdown */}
          {subTab === 'folders' && currentFolder && (
            <div className="space-y-2">
              <div className="flex flex-wrap items-center gap-1 text-xs bg-slate-100 dark:bg-slate-800/60 px-3 py-1.5 rounded">
                {folderTrail.map((node, idx) => (
                  <span key={`${node.path}-${idx}`} className="inline-flex items-center gap-1">
                    {idx > 0 && <ChevronRight className="h-3 w-3 text-slate-500" />}
                    <button
                      onClick={() => setFolderTrail(folderTrail.slice(0, idx + 1))}
                      className={`font-mono-metric hover:underline ${
                        idx === folderTrail.length - 1 ? 'font-semibold text-indigo-400' : 'text-slate-500'
                      }`}
                    >
                      {node.name}
                    </button>
                  </span>
                ))}
              </div>

              <div className="overflow-x-auto rounded-lg border border-slate-200 dark:border-slate-800">
                <table className="w-full text-left text-xs">
                  <thead className="border-b border-slate-200 dark:border-slate-800 text-[11px] uppercase text-slate-500">
                    <tr>
                      <th className="py-2 px-3">Name</th>
                      <th className="py-2 px-3 w-36">Share</th>
                      <th className="py-2 px-3 text-right w-28">Size</th>
                      <th className="py-2 px-3 text-right w-24">Files</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-100 dark:divide-slate-800/60">
                    {(currentFolder.children ?? []).map((child) => {
                      const pct = currentFolder.sizeBytes > 0 ? (child.sizeBytes / currentFolder.sizeBytes) * 100 : 0;
                      const canDrill = child.isDirectory && child.children && child.children.length > 0;
                      return (
                        <tr
                          key={`${child.path}-${child.name}`}
                          onClick={() => canDrill && setFolderTrail([...folderTrail, child])}
                          className={canDrill ? 'cursor-pointer hover:bg-slate-100 dark:hover:bg-slate-800/50' : ''}
                        >
                          <td className="py-1.5 px-3">
                            <div className="flex items-center gap-2">
                              {child.isDirectory ? (
                                <Folder className="h-3.5 w-3.5 text-amber-400 shrink-0" />
                              ) : (
                                <FileIcon className="h-3.5 w-3.5 text-slate-400 shrink-0" />
                              )}
                              <span className="font-mono-metric truncate">{child.name}</span>
                            </div>
                          </td>
                          <td className="py-1.5 px-3">
                            <div className="flex items-center gap-2">
                              <div className="h-1.5 flex-1 rounded bg-slate-200 dark:bg-slate-800 overflow-hidden">
                                <div
                                  className="h-full bg-indigo-500"
                                  style={{ width: `${Math.min(100, Math.max(0.5, pct))}%` }}
                                />
                              </div>
                              <span className="font-mono-metric text-[10px] w-10 text-right">{pct.toFixed(1)}%</span>
                            </div>
                          </td>
                          <td className="py-1.5 px-3 text-right font-mono-metric">{formatBytes(child.sizeBytes)}</td>
                          <td className="py-1.5 px-3 text-right font-mono-metric text-slate-500">{child.fileCount.toLocaleString()}</td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            </div>
          )}

          {/* Top 50 Largest Files */}
          {subTab === 'largest' && (
            <div className="space-y-2">
              <div className="relative w-72 max-w-full">
                <Search className="h-3.5 w-3.5 text-slate-400 absolute left-2.5 top-2" />
                <input
                  value={fileQuery}
                  onChange={(e) => setFileQuery(e.target.value)}
                  placeholder="Filter by path or extension..."
                  className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 pl-8 pr-2.5 py-1.5 text-xs"
                />
              </div>

              <div className="overflow-x-auto rounded-lg border border-slate-200 dark:border-slate-800 max-h-[420px]">
                <table className="w-full text-left text-xs">
                  <thead className="sticky top-0 bg-white dark:bg-slate-900 border-b border-slate-200 dark:border-slate-800 text-[11px] uppercase text-slate-500">
                    <tr>
                      <th className="py-2 px-3">Path</th>
                      <th className="py-2 px-3 w-24">Ext</th>
                      <th className="py-2 px-3 text-right w-28">Size</th>
                      <th className="py-2 px-3 text-right w-36">Modified</th>
                      <th className="py-2 px-3 w-12"></th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-100 dark:divide-slate-800/60">
                    {filteredLargest.map((f) => (
                      <tr key={f.fullPath} className="hover:bg-slate-50 dark:hover:bg-slate-800/40">
                        <td className="py-1.5 px-3 font-mono-metric break-all">{f.fullPath}</td>
                        <td className="py-1.5 px-3 font-mono-metric text-slate-400">{f.extension}</td>
                        <td className="py-1.5 px-3 text-right font-mono-metric font-semibold text-indigo-400">
                          {formatBytes(f.sizeBytes)}
                        </td>
                        <td className="py-1.5 px-3 text-right font-mono-metric text-[11px] text-slate-500">
                          {f.lastModifiedUtc ? new Date(f.lastModifiedUtc).toLocaleDateString() : '—'}
                        </td>
                        <td className="py-1.5 px-3 text-right">
                          <button
                            onClick={() => handleCopyPath(f.fullPath)}
                            title="Copy path"
                            className="p-1 rounded hover:bg-slate-200 dark:hover:bg-slate-700"
                          >
                            {copiedPath === f.fullPath ? (
                              <Check className="h-3.5 w-3.5 text-emerald-400" />
                            ) : (
                              <Copy className="h-3.5 w-3.5 text-slate-400" />
                            )}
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
      )}
    </div>
  );
}
