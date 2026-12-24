namespace OpenServerMonitor.Shared.Models;

public enum DiskAnalysisStatus
{
    Pending = 0,
    Running = 1,
    Completed = 2,
    Failed = 3
}

public sealed class DiskScanCommandDto
{
    public Guid ScanId { get; set; }
    public string MountPoint { get; set; } = string.Empty;
    public int MaxDepth { get; set; } = 4;
    public int TimeoutSeconds { get; set; } = 120;
}

public sealed class DiskAnalysisResultDto
{
    public Guid ScanId { get; set; }
    public string MountPoint { get; set; } = string.Empty;
    public DiskAnalysisStatus Status { get; set; } = DiskAnalysisStatus.Completed;
    public string? ErrorMessage { get; set; }
    public long TotalScannedBytes { get; set; }
    public long TotalFiles { get; set; }
    public long TotalDirectories { get; set; }
    public int SkippedDirectories { get; set; }
    public bool IsPartial { get; set; }
    public int DurationMs { get; set; }
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime CompletedAtUtc { get; set; } = DateTime.UtcNow;

    public StorageNodeDto? RootNode { get; set; }
    public List<ExtensionStatDto> TopExtensions { get; set; } = [];
    public List<LargestFileDto> LargestFiles { get; set; } = [];
}

public sealed class StorageNodeDto
{
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public long FileCount { get; set; }
    public long DirectoryCount { get; set; }
    public bool IsDirectory { get; set; }
    public string? Extension { get; set; }
    public List<StorageNodeDto> Children { get; set; } = [];
}

public sealed class ExtensionStatDto
{
    public string Extension { get; set; } = string.Empty;
    public long TotalBytes { get; set; }
    public long FileCount { get; set; }
    public double PercentOfScanned { get; set; }
}

public sealed class LargestFileDto
{
    public string Name { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Extension { get; set; } = string.Empty;
    public DateTime LastModifiedUtc { get; set; }
}
