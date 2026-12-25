namespace OpenServerMonitor.Shared.Models;

public sealed class ServicesSnapshotDto
{
    public OsPlatformType OsType { get; set; }
    public DateTime CollectedAtUtc { get; set; } = DateTime.UtcNow;
    public List<ServiceItemDto> Services { get; set; } = [];
    public List<ScheduledTaskDto> ScheduledTasks { get; set; } = [];
    public bool TaskHistoryEnabled { get; set; } = true;
}

public sealed class ServiceItemDto
{
    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string SubState { get; set; } = string.Empty;
    public string StartupType { get; set; } = string.Empty;
    public string Account { get; set; } = string.Empty;
    public int? Pid { get; set; }
    public long? MemoryBytes { get; set; }
    public int? ExitCode { get; set; }
    public bool IsFailed { get; set; }
    public string FailureReason { get; set; } = string.Empty;
    public DateTime? StartedAtUtc { get; set; }
    public List<ServiceLogLineDto> RecentLogs { get; set; } = [];
}

public sealed class ServiceLogLineDto
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string Level { get; set; } = "Information";
    public int EventId { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class ScheduledTaskDto
{
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public DateTime? LastRunTimeUtc { get; set; }
    public DateTime? NextRunTimeUtc { get; set; }
    public long? LastTaskResult { get; set; }
    public string LastTaskResultText { get; set; } = string.Empty;
    public int NumberOfMissedRuns { get; set; }
    public string ActionsSummary { get; set; } = string.Empty;
    public List<ScheduledTaskRunDto> RunHistory { get; set; } = [];
}

public sealed class ScheduledTaskRunDto
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public int EventId { get; set; }
    public string Outcome { get; set; } = string.Empty;
    public string ResultCode { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public sealed class ServiceLogCommandDto
{
    public Guid RequestId { get; set; }
    public string ServiceName { get; set; } = string.Empty;
    public int MaxLines { get; set; } = 100;
}

public sealed class ServiceLogResultDto
{
    public Guid RequestId { get; set; }
    public string ServiceName { get; set; } = string.Empty;
    public string Status { get; set; } = "Completed";
    public string? ErrorMessage { get; set; }
    public List<ServiceLogLineDto> Lines { get; set; } = [];
    public DateTime CompletedAtUtc { get; set; } = DateTime.UtcNow;
}
