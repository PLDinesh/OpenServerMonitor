import { useEffect, useState } from 'react';
import { Check, Copy, Download, Terminal } from 'lucide-react';
import { apiFetch } from '../api';
import { formatBytes, type InstallerFile } from '../types';

export function InstallersView() {
  const [files, setFiles] = useState<InstallerFile[]>([]);
  const [copiedKey, setCopiedKey] = useState<string | null>(null);

  useEffect(() => {
    apiFetch<{ files: InstallerFile[] }>('/api/v1/installers')
      .then((r) => setFiles(r.files))
      .catch(() => {});
  }, []);

  const copy = (key: string, val: string) => {
    navigator.clipboard.writeText(val).catch(() => {});
    setCopiedKey(key);
    window.setTimeout(() => setCopiedKey(null), 1500);
  };

  return (
    <div className="space-y-4">
      <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-3">
        <h3 className="text-sm font-semibold flex items-center gap-2">
          <Download className="h-4 w-4 text-sky-400" /> Available Agent Installers
        </h3>
        {files.length === 0 ? (
          <p className="text-xs text-slate-500">
            No installer binaries are currently placed in the server's installers directory. Build packages via CI/CD or mount release artifacts into <code className="font-mono-metric">/app/installers</code>.
          </p>
        ) : (
          <div className="divide-y divide-slate-200 dark:divide-slate-800">
            {files.map((f) => (
              <div key={f.name} className="py-3 flex flex-wrap items-center justify-between gap-3 text-xs">
                <div className="min-w-0">
                  <div className="font-mono-metric font-medium">{f.name}</div>
                  <div className="flex items-center gap-2 text-[11px] text-slate-500 mt-0.5">
                    <span>{formatBytes(f.sizeBytes)}</span>
                    <span>·</span>
                    <span className="font-mono-metric truncate max-w-md">SHA256: {f.sha256}</span>
                    <button onClick={() => copy(f.name, f.sha256)} className="hover:text-slate-200">
                      {copiedKey === f.name ? <Check className="h-3 w-3 text-emerald-400" /> : <Copy className="h-3 w-3" />}
                    </button>
                  </div>
                </div>
                <a href={f.downloadUrl} className="rounded-md bg-indigo-600 px-3.5 py-1.5 text-white hover:bg-indigo-500">Download</a>
              </div>
            ))}
          </div>
        )}
      </div>

      <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
        <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-2 text-xs">
          <h4 className="font-semibold flex items-center gap-2"><Terminal className="h-4 w-4 text-emerald-400" /> Agent Setup Quickstart</h4>
          <pre className="rounded-md bg-slate-950 p-3 font-mono-metric text-[11px] text-slate-300 overflow-x-auto">
{`# 1. Generate Ed25519 key pair (prints Public Key)
openservermonitor-agent init

# 2. Register the Public Key under Management -> Servers

# 3. View or rotate key later
openservermonitor-agent show-key
openservermonitor-agent rotate-key`}
          </pre>
        </div>

        <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-2 text-xs">
          <h4 className="font-semibold">Linux & Windows Service Paths</h4>
          <ul className="space-y-1.5 text-slate-500 dark:text-slate-400 font-mono-metric text-[11px]">
            <li><strong className="font-sans text-slate-700 dark:text-slate-200">Linux unit:</strong> /etc/systemd/system/openservermonitor-agent.service</li>
            <li><strong className="font-sans text-slate-700 dark:text-slate-200">Linux data:</strong> /var/lib/openservermonitor-agent/</li>
            <li><strong className="font-sans text-slate-700 dark:text-slate-200">Windows service:</strong> OpenServerMonitor Agent</li>
            <li><strong className="font-sans text-slate-700 dark:text-slate-200">Windows data:</strong> %ProgramData%\OpenServerMonitor\agent\</li>
          </ul>
        </div>
      </div>
    </div>
  );
}
