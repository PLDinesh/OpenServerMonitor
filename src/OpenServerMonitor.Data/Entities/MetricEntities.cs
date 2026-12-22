namespace OpenServerMonitor.Data.Entities;

public sealed class CpuMetric
{
    public long Id { get; set; }
    public Guid AgentId { get; set; }
    public DateTime RecordedAtUtc { get; set; }
    public double TotalPercent { get; set; }
    public double UserPercent { get; set; }
    public double SystemPercent { get; set; }
    public double IoWaitPercent { get; set; }
    public double IdlePercent { get; set; }
    public string PerCorePercentJson { get; set; } = "[]";
    public double? LoadAverage1m { get; set; }
    public double? LoadAverage5m { get; set; }
    public double? LoadAverage15m { get; set; }
    public int CoreCount { get; set; }
}

public sealed class MemoryMetric
{
    public long Id { get; set; }
    public Guid AgentId { get; set; }
    public DateTime RecordedAtUtc { get; set; }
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

public sealed class DiskMetric
{
    public long Id { get; set; }
    public Guid AgentId { get; set; }
    public DateTime RecordedAtUtc { get; set; }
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

public sealed class ProcessMetric
{
    public long Id { get; set; }
    public Guid AgentId { get; set; }
    public DateTime RecordedAtUtc { get; set; }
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

public sealed class SessionMetric
{
    public long Id { get; set; }
    public Guid AgentId { get; set; }
    public DateTime RecordedAtUtc { get; set; }
    public string SessionId { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string SessionType { get; set; } = string.Empty;
    public string ClientHost { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public DateTime? LogonTimeUtc { get; set; }
}

public sealed class NetworkMetric
{
    public long Id { get; set; }
    public Guid AgentId { get; set; }
    public DateTime RecordedAtUtc { get; set; }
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

public sealed class SystemLogEntry
{
    public long Id { get; set; }
    public Guid AgentId { get; set; }
    public DateTime RecordedAtUtc { get; set; }
    public string Channel { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public int EventId { get; set; }
    public int Level { get; set; }
    public string Message { get; set; } = string.Empty;
}
