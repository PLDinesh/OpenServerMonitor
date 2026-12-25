namespace OpenServerMonitor.Shared.Models;

public sealed class MetricBatchDto
{
    public Guid BatchId { get; set; } = Guid.NewGuid();
    public Guid AgentId { get; set; }
    public DateTime RecordedAtUtc { get; set; } = DateTime.UtcNow;
    public string? Hostname { get; set; }
    public OsPlatformType OsType { get; set; }
    public string? OsVersion { get; set; }
    public string? Architecture { get; set; }
    public string? AgentVersion { get; set; }
    public string? AwsInstanceId { get; set; }
    public string? AwsRegion { get; set; }
    public string? AwsInstanceType { get; set; }

    public CpuMetricDto? Cpu { get; set; }
    public MemoryMetricDto? Memory { get; set; }
    public List<DiskMetricDto> Disks { get; set; } = [];
    public List<ProcessMetricDto> Processes { get; set; } = [];
    public List<SessionMetricDto> Sessions { get; set; } = [];
    public List<NetworkMetricDto> NetworkInterfaces { get; set; } = [];
    public List<SystemLogEntryDto> SystemLogs { get; set; } = [];
    public SystemInfoDto? SystemInfo { get; set; }
    public List<PhysicalDiskHealthDto>? PhysicalDisks { get; set; }
    public List<DiskAnalysisResultDto>? DiskAnalysisResults { get; set; }
    public ServicesSnapshotDto? ServicesSnapshot { get; set; }
    public List<ServiceLogResultDto>? ServiceLogResults { get; set; }
}

public sealed class SystemLogEntryDto
{
    public DateTime RecordedAtUtc { get; set; } = DateTime.UtcNow;
    public string Channel { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public int EventId { get; set; }
    public SystemLogLevel Level { get; set; } = SystemLogLevel.Warning;
    public string Message { get; set; } = string.Empty;
}

public sealed class CpuMetricDto
{
    public double TotalPercent { get; set; }
    public double UserPercent { get; set; }
    public double SystemPercent { get; set; }
    public double IoWaitPercent { get; set; }
    public double IdlePercent { get; set; }
    public double[] PerCorePercent { get; set; } = [];
    public double? LoadAverage1m { get; set; }
    public double? LoadAverage5m { get; set; }
    public double? LoadAverage15m { get; set; }
    public int CoreCount { get; set; }
}

public sealed class MemoryMetricDto
{
    public long TotalBytes { get; set; }
    public long UsedBytes { get; set; }
    public long AvailableBytes { get; set; }
    public long CachedBytes { get; set; }
    public long BuffersBytes { get; set; }
    public double UsedPercent { get; set; }
    public long SwapTotalBytes { get; set; }
    public long SwapUsedBytes { get; set; }
    public double SwapUsedPercent { get; set; }
}

public sealed class DiskMetricDto
{
    public string MountPoint { get; set; } = string.Empty;
    public string Filesystem { get; set; } = string.Empty;
    public long TotalBytes { get; set; }
    public long UsedBytes { get; set; }
    public long FreeBytes { get; set; }
    public double UsedPercent { get; set; }
    public double ReadIops { get; set; }
    public double WriteIops { get; set; }
    public double ReadBytesPerSec { get; set; }
    public double WriteBytesPerSec { get; set; }
}

public sealed class ProcessMetricDto
{
    public int Pid { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public double CpuPercent { get; set; }
    public long WorkingSetBytes { get; set; }
    public long PrivateBytes { get; set; }
    public string CommandLine { get; set; } = string.Empty;
    public int ThreadCount { get; set; }
}

public sealed class SessionMetricDto
{
    public string SessionId { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string SessionType { get; set; } = string.Empty;
    public string ClientHost { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public DateTime? LogonTimeUtc { get; set; }
}

public sealed class NetworkMetricDto
{
    public string InterfaceName { get; set; } = string.Empty;
    public string MacAddress { get; set; } = string.Empty;
    public string Ipv4Addresses { get; set; } = string.Empty;
    public string Ipv6Addresses { get; set; } = string.Empty;
    public long LinkSpeedMbps { get; set; }
    public string Status { get; set; } = string.Empty;
    public double RxBytesPerSec { get; set; }
    public double TxBytesPerSec { get; set; }
    public double RxPacketsPerSec { get; set; }
    public double TxPacketsPerSec { get; set; }
    public long RxErrors { get; set; }
    public long TxErrors { get; set; }
    public long RxDrops { get; set; }
    public long TxDrops { get; set; }
}

public sealed class AgentConfigDto
{
    public int ConfigVersion { get; set; } = 1;
    public int CollectionIntervalSeconds { get; set; } = Constants.DefaultCollectionIntervalSeconds;
    public List<string> ExcludedDisks { get; set; } = [];
    public bool LogCollectionEnabled { get; set; } = true;
    public SystemLogLevel MinLogLevel { get; set; } = SystemLogLevel.Warning;
    public List<string> LogChannels { get; set; } = ["System", "Application"];
}

public sealed class IngestResponseDto
{
    public bool Accepted { get; set; } = true;
    public Guid BatchId { get; set; }
    public AgentConfigDto Config { get; set; } = new();
    public List<DiskScanCommandDto> PendingDiskScans { get; set; } = [];
    public List<ServiceLogCommandDto> PendingServiceLogRequests { get; set; } = [];
}
