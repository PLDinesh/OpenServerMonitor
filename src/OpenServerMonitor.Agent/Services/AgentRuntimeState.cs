using Microsoft.Extensions.Options;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Agent.Services;

/// <summary>
/// Thread-safe runtime configuration synced dynamically from OpenServerMonitor.Manager responses.
/// </summary>
public sealed class AgentRuntimeState
{
    private readonly object _lock = new();
    private int _configVersion = 1;
    private int _collectionIntervalSeconds;
    private List<string> _excludedDisks;
    private bool _logCollectionEnabled = true;
    private SystemLogLevel _minLogLevel = SystemLogLevel.Warning;
    private List<string> _logChannels = ["System", "Application"];
    private readonly Queue<DiskScanCommandDto> _pendingDiskScans = new();
    private readonly HashSet<Guid> _seenDiskScanIds = [];
    private readonly Queue<DiskAnalysisResultDto> _completedDiskScans = new();

    public AgentRuntimeState(IOptions<AgentOptions> options)
    {
        _collectionIntervalSeconds = Math.Max(5, options.Value.CollectionIntervalSeconds);
        _excludedDisks = [.. options.Value.ExcludedDisks];
    }

    public int CollectionIntervalSeconds
    {
        get { lock (_lock) return _collectionIntervalSeconds; }
    }

    public IReadOnlyList<string> ExcludedDisks
    {
        get { lock (_lock) return [.. _excludedDisks]; }
    }

    public bool LogCollectionEnabled
    {
        get { lock (_lock) return _logCollectionEnabled; }
    }

    public SystemLogLevel MinLogLevel
    {
        get { lock (_lock) return _minLogLevel; }
    }

    public IReadOnlyList<string> LogChannels
    {
        get { lock (_lock) return [.. _logChannels]; }
    }

    public void ApplyConfig(AgentConfigDto? config)
    {
        if (config is null) return;
        lock (_lock)
        {
            if (config.ConfigVersion >= _configVersion)
            {
                _configVersion = config.ConfigVersion;
                if (config.CollectionIntervalSeconds >= 5)
                    _collectionIntervalSeconds = config.CollectionIntervalSeconds;
                _excludedDisks = config.ExcludedDisks ?? [];
                _logCollectionEnabled = config.LogCollectionEnabled;
                _minLogLevel = config.MinLogLevel;
                if (config.LogChannels is { Count: > 0 })
                    _logChannels = config.LogChannels;
            }
        }
    }

    public void EnqueueDiskScans(IEnumerable<DiskScanCommandDto>? scans)
    {
        if (scans is null) return;
        lock (_lock)
        {
            foreach (var scan in scans)
            {
                if (scan.ScanId == Guid.Empty || string.IsNullOrWhiteSpace(scan.MountPoint))
                    continue;
                if (_seenDiskScanIds.Add(scan.ScanId))
                {
                    _pendingDiskScans.Enqueue(scan);
                }
            }

            if (_seenDiskScanIds.Count > 500)
                _seenDiskScanIds.Clear();
        }
    }

    public bool TryDequeueDiskScan(out DiskScanCommandDto command)
    {
        lock (_lock)
        {
            if (_pendingDiskScans.Count > 0)
            {
                command = _pendingDiskScans.Dequeue();
                return true;
            }
        }
        command = null!;
        return false;
    }

    public void EnqueueDiskAnalysisResult(DiskAnalysisResultDto result)
    {
        lock (_lock)
        {
            _completedDiskScans.Enqueue(result);
        }
    }

    public List<DiskAnalysisResultDto> DrainDiskAnalysisResults()
    {
        lock (_lock)
        {
            if (_completedDiskScans.Count == 0) return [];
            var list = new List<DiskAnalysisResultDto>(_completedDiskScans.Count);
            while (_completedDiskScans.Count > 0)
                list.Add(_completedDiskScans.Dequeue());
            return list;
        }
    }
}
