import { useState } from 'react';
import { Check, Pencil, Plus, Trash2, X } from 'lucide-react';
import { apiFetch } from '../api';
import type { GroupsResponse, ServerGroupNode } from '../types';

interface GroupsManagementViewProps {
  groupsData: GroupsResponse;
  onRefreshGroups: () => void;
}

export function GroupsManagementView({ groupsData, onRefreshGroups }: GroupsManagementViewProps) {
  const [name, setName] = useState('');
  const [tag, setTag] = useState('');
  const [description, setDescription] = useState('');
  const [banner, setBanner] = useState<{ kind: 'ok' | 'err'; text: string } | null>(null);

  const [editingId, setEditingId] = useState<string | null>(null);
  const [editName, setEditName] = useState('');
  const [editTag, setEditTag] = useState('');
  const [editDesc, setEditDesc] = useState('');

  async function handleCreate(e: React.FormEvent) {
    e.preventDefault();
    setBanner(null);
    try {
      await apiFetch('/api/v1/groups', {
        method: 'POST',
        body: JSON.stringify({ name: name.trim(), tag: tag.trim() || null, description: description.trim() || null }),
      });
      setName(''); setTag(''); setDescription('');
      setBanner({ kind: 'ok', text: 'Group created.' });
      onRefreshGroups();
    } catch (err) {
      setBanner({ kind: 'err', text: (err as Error).message });
    }
  }

  function startEdit(g: ServerGroupNode) {
    setEditingId(g.id);
    setEditName(g.name);
    setEditTag(g.tag ?? '');
    setEditDesc(g.description ?? '');
  }

  async function saveEdit(id: string) {
    setBanner(null);
    try {
      await apiFetch(`/api/v1/groups/${id}`, {
        method: 'PUT',
        body: JSON.stringify({ name: editName.trim(), tag: editTag.trim() || null, description: editDesc.trim() || null }),
      });
      setEditingId(null);
      setBanner({ kind: 'ok', text: 'Group updated.' });
      onRefreshGroups();
    } catch (err) {
      setBanner({ kind: 'err', text: (err as Error).message });
    }
  }

  async function handleDelete(g: ServerGroupNode) {
    if (!window.confirm(`Delete group "${g.name}"? Servers in this group will become Ungrouped.`)) return;
    try {
      await apiFetch(`/api/v1/groups/${g.id}`, { method: 'DELETE' });
      setBanner({ kind: 'ok', text: `Deleted group "${g.name}".` });
      onRefreshGroups();
    } catch (err) {
      setBanner({ kind: 'err', text: (err as Error).message });
    }
  }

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

      <form onSubmit={handleCreate} className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 p-4 space-y-3 text-xs">
        <h3 className="text-sm font-semibold">Create Server Group</h3>
        <div className="grid grid-cols-1 md:grid-cols-3 gap-3">
          <div>
            <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">Group Name *</label>
            <input required value={name} onChange={(e) => setName(e.target.value)} placeholder="e.g. Production EU" className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2" />
          </div>
          <div>
            <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">Tag</label>
            <input value={tag} onChange={(e) => setTag(e.target.value)} placeholder="e.g. prod" className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2" />
          </div>
          <div>
            <label className="block text-[11px] font-medium text-slate-500 dark:text-slate-400 mb-1">Description</label>
            <input value={description} onChange={(e) => setDescription(e.target.value)} placeholder="Optional notes" className="w-full rounded-md border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-3 py-2" />
          </div>
        </div>
        <button type="submit" className="inline-flex items-center gap-1.5 rounded-md bg-indigo-600 px-4 py-1.5 font-medium text-white hover:bg-indigo-500">
          <Plus className="h-3.5 w-3.5" /> Create Group
        </button>
      </form>

      <div className="rounded-lg border border-slate-200 dark:border-slate-800 bg-white dark:bg-slate-900 overflow-hidden">
        <div className="border-b border-slate-200 dark:border-slate-800 px-4 py-3">
          <h3 className="text-sm font-semibold">Existing Groups ({groupsData.groups.length})</h3>
        </div>
        <div className="divide-y divide-slate-200 dark:divide-slate-800">
          {groupsData.groups.length === 0 ? (
            <p className="p-6 text-center text-xs text-slate-500">No groups yet. Create one above to organize your servers.</p>
          ) : groupsData.groups.map((g) => (
            <div key={g.id} className="p-4 flex flex-wrap items-center justify-between gap-3 text-xs">
              {editingId === g.id ? (
                <div className="flex-1 grid grid-cols-1 sm:grid-cols-3 gap-2">
                  <input value={editName} onChange={(e) => setEditName(e.target.value)} className="rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-2.5 py-1.5" />
                  <input value={editTag} onChange={(e) => setEditTag(e.target.value)} placeholder="Tag" className="rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-2.5 py-1.5" />
                  <input value={editDesc} onChange={(e) => setEditDesc(e.target.value)} placeholder="Description" className="rounded border border-slate-300 dark:border-slate-700 bg-slate-50 dark:bg-slate-800 px-2.5 py-1.5" />
                </div>
              ) : (
                <div>
                  <div className="flex items-center gap-2">
                    <span className="font-semibold text-sm">{g.name}</span>
                    {g.tag && <span className="rounded bg-slate-200 dark:bg-slate-800 px-1.5 py-0.5 text-[10px]">{g.tag}</span>}
                    <span className="font-mono-metric text-[11px] text-slate-500">{g.servers.length} servers</span>
                  </div>
                  {g.description && <p className="text-[11px] text-slate-500 mt-0.5">{g.description}</p>}
                </div>
              )}

              <div className="flex items-center gap-1.5">
                {editingId === g.id ? (
                  <>
                    <button onClick={() => saveEdit(g.id)} className="inline-flex items-center gap-1 rounded bg-emerald-600 px-2.5 py-1 text-white hover:bg-emerald-500">
                      <Check className="h-3.5 w-3.5" /> Save
                    </button>
                    <button onClick={() => setEditingId(null)} className="rounded border border-slate-300 dark:border-slate-700 px-2.5 py-1">Cancel</button>
                  </>
                ) : (
                  <>
                    <button onClick={() => startEdit(g)} className="rounded p-1.5 text-slate-400 hover:bg-slate-200 dark:hover:bg-slate-800 hover:text-indigo-400" title="Edit Group">
                      <Pencil className="h-3.5 w-3.5" />
                    </button>
                    <button onClick={() => handleDelete(g)} className="rounded p-1.5 text-slate-400 hover:bg-slate-200 dark:hover:bg-slate-800 hover:text-rose-400" title="Delete Group">
                      <Trash2 className="h-3.5 w-3.5" />
                    </button>
                  </>
                )}
              </div>
            </div>
          ))}
        </div>
      </div>
    </div>
  );
}
