namespace OpenServerMonitor.Shared.Models;

public sealed class PhysicalDiskHealthDto
{
    public string DeviceId { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string SerialNumber { get; set; } = string.Empty;
    public string FirmwareVersion { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string BusType { get; set; } = "Unknown";
    public string MediaType { get; set; } = "Unknown";
    public string MediumLabel { get; set; } = "Unknown Disk";
    public List<string> MountPoints { get; set; } = [];

    public bool SmartSupported { get; set; }
    public string HealthStatus { get; set; } = "Unavailable";
    public double? LifeRemainingPercent { get; set; }
    public double? TemperatureC { get; set; }
    public long? TotalBytesWritten { get; set; }
    public long? TotalBytesRead { get; set; }
    public long? PowerOnHours { get; set; }
    public long? PowerCycleCount { get; set; }
    public long? ReallocatedSectors { get; set; }
    public long? PendingSectors { get; set; }
    public long? MediaErrors { get; set; }
    public double? AvailableSparePercent { get; set; }
    public string DataSource { get; set; } = string.Empty;
    public DateTime CollectedAtUtc { get; set; } = DateTime.UtcNow;
}
