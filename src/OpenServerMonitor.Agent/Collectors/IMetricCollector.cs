using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Agent.Collectors;

public interface IMetricCollector
{
    Task<MetricBatchDto> CollectAsync(
        Guid agentId,
        IReadOnlyCollection<string> excludedDisks,
        AwsEc2Metadata? awsMetadata,
        CancellationToken cancellationToken = default);
}

public static class DiskExclusionHelper
{
    public static bool IsExcluded(string mountPoint, IReadOnlyCollection<string> excludedDisks)
    {
        if (excludedDisks.Count == 0 || string.IsNullOrWhiteSpace(mountPoint))
            return false;

        var normalized = NormalizeMount(mountPoint);
        foreach (var ex in excludedDisks)
        {
            if (string.IsNullOrWhiteSpace(ex)) continue;
            if (string.Equals(normalized, NormalizeMount(ex), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string NormalizeMount(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length > 1 && (trimmed.EndsWith('\\') || trimmed.EndsWith('/')))
            return trimmed.TrimEnd('\\', '/');
        return trimmed;
    }
}
