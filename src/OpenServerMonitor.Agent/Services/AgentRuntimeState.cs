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
            }
        }
    }
}
