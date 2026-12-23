namespace OpenServerMonitor.Shared.Models;

public sealed class SystemInfoDto
{
    public string CpuModel { get; set; } = string.Empty;
    public int PhysicalCores { get; set; }
    public int LogicalCores { get; set; }
    public string OsName { get; set; } = string.Empty;
    public string OsVersion { get; set; } = string.Empty;
    public string KernelVersion { get; set; } = string.Empty;
    public string Architecture { get; set; } = string.Empty;
    public long UptimeSeconds { get; set; }
    public string PackageManager { get; set; } = string.Empty;
    public DateTime CollectedAtUtc { get; set; } = DateTime.UtcNow;

    public List<InstalledPackageDto> InstalledPackages { get; set; } = [];
    public List<DeployedUpdateDto> DeployedUpdates { get; set; } = [];
    public List<PendingUpdateDto> PendingUpdates { get; set; } = [];
}

public sealed class InstalledPackageDto
{
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string PublisherOrArch { get; set; } = string.Empty;
    public string InstallDate { get; set; } = string.Empty;
}

public sealed class DeployedUpdateDto
{
    public string HotFixId { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string InstalledOn { get; set; } = string.Empty;
    public string InstalledBy { get; set; } = string.Empty;
}

public sealed class PendingUpdateDto
{
    public string Name { get; set; } = string.Empty;
    public string CurrentVersion { get; set; } = string.Empty;
    public string AvailableVersion { get; set; } = string.Empty;
    public string CategoryOrRepo { get; set; } = string.Empty;
    public bool IsSecurity { get; set; }
}
