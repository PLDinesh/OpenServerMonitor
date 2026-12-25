using OpenServerMonitor.Shared;

namespace OpenServerMonitor.Agent;

public sealed class AgentOptions
{
    public const string SectionName = "Agent";

    public string ManagerUrl { get; set; } = "http://localhost:5100";
    public string DataDirectory { get; set; } = GetDefaultDataDirectory();
    public Guid? AgentId { get; set; }
    public int CollectionIntervalSeconds { get; set; } = Constants.DefaultCollectionIntervalSeconds;
    public int PushIntervalSeconds { get; set; } = 15;
    public int InventoryIntervalMinutes { get; set; } = 360; // 6 hours
    public int DiskHealthIntervalMinutes { get; set; } = 15; // 15 minutes
    public int ServicesIntervalMinutes { get; set; } = 5; // 5 minutes
    public int RetentionHours { get; set; } = Constants.DefaultRetentionHours;
    public int MaxBatchSize { get; set; } = 10;
    public string BufferProvider { get; set; } = "sqlite-wal";
    public bool EnableAwsMetadata { get; set; } = true;
    public List<string> ExcludedDisks { get; set; } = [];

    public static string GetDefaultDataDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "OpenServerMonitor",
                "agent");
        }
        return "/var/lib/openservermonitor-agent";
    }
}
