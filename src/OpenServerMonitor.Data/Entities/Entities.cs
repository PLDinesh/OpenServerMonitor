using OpenServerMonitor.Shared;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Data.Entities;

public sealed class ServerGroup
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Tag { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public ICollection<Agent> Agents { get; set; } = [];
}

public sealed class Agent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Hostname { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public OsPlatformType OsType { get; set; } = OsPlatformType.Unknown;
    public string? OsVersion { get; set; }
    public string? Architecture { get; set; }
    public string? AgentVersion { get; set; }

    // Ed25519 dual-key authentication (ADR-002)
    public string PublicKey { get; set; } = string.Empty;
    public string? PendingPublicKey { get; set; }
    public DateTime? KeyRotatedAtUtc { get; set; }

    public Guid? GroupId { get; set; }
    public ServerGroup? Group { get; set; }

    public AgentStatus Status { get; set; } = AgentStatus.Pending;
    public DateTime? LastSeenUtc { get; set; }
    public int CollectionIntervalSeconds { get; set; } = Constants.DefaultCollectionIntervalSeconds;
    public int ConfigVersion { get; set; } = 1;
    public string ExcludedDisksJson { get; set; } = "[]";

    // Read-only System Log collection (Windows Event Log / Linux journald)
    public bool LogCollectionEnabled { get; set; } = true;
    public SystemLogLevel MinLogLevel { get; set; } = SystemLogLevel.Warning;
    public string LogChannelsJson { get; set; } = "[\"System\",\"Application\"]";

    // Optional AWS EC2 metadata
    public string? AwsInstanceId { get; set; }
    public string? AwsRegion { get; set; }
    public string? AwsInstanceType { get; set; }

    // Per-server alert thresholds
    public double CpuAlertThreshold { get; set; } = Constants.DefaultCpuAlertThreshold;
    public double MemoryAlertThreshold { get; set; } = Constants.DefaultMemoryAlertThreshold;
    public double DiskAlertThreshold { get; set; } = Constants.DefaultDiskAlertThreshold;

    // Optional encrypted notification webhook URLs
    public string? GoogleChatWebhookEncrypted { get; set; }
    public string? TeamsWebhookEncrypted { get; set; }
    public bool EmailAlertsEnabled { get; set; }
    public string? EmailRecipients { get; set; }

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class AlertEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AgentId { get; set; }
    public Agent? Agent { get; set; }
    public string RuleKey { get; set; } = string.Empty;
    public AlertSeverity Severity { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public double? MetricValue { get; set; }
    public double? ThresholdValue { get; set; }
    public bool IsResolved { get; set; }
    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ResolvedAtUtc { get; set; }
}

public sealed class NotificationLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AgentId { get; set; }
    public Guid? AlertEventId { get; set; }
    public string RuleKey { get; set; } = string.Empty;
    public NotificationChannel Channel { get; set; }
    public string? ExternalThreadKey { get; set; }
    public DateTime SentAtUtc { get; set; } = DateTime.UtcNow;
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class AppUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Email { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public UserRole Role { get; set; } = UserRole.ReadOnly;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAtUtc { get; set; }
}

public sealed class UserInvite
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Email { get; set; } = string.Empty;
    public UserRole Role { get; set; } = UserRole.ReadOnly;
    public string TokenHash { get; set; } = string.Empty;
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? AcceptedAtUtc { get; set; }
    public Guid InvitedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class SmtpConfiguration
{
    public int Id { get; set; } = 1;
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public bool UseTls { get; set; } = true;
    public string? Username { get; set; }
    public string? PasswordEncrypted { get; set; }
    public string FromAddress { get; set; } = string.Empty;
    public string FromName { get; set; } = "OpenServerMonitor";
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class AuditLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? UserId { get; set; }
    public string UserEmail { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string TargetType { get; set; } = string.Empty;
    public string? TargetId { get; set; }
    public string? Details { get; set; }
    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class AgentSystemInventory
{
    public Guid AgentId { get; set; }
    public Agent? Agent { get; set; }
    public string CpuModel { get; set; } = string.Empty;
    public int PhysicalCores { get; set; }
    public int LogicalCores { get; set; }
    public string OsName { get; set; } = string.Empty;
    public string OsVersion { get; set; } = string.Empty;
    public string KernelVersion { get; set; } = string.Empty;
    public string Architecture { get; set; } = string.Empty;
    public long UptimeSeconds { get; set; }
    public string PackageManager { get; set; } = string.Empty;
    public string InstalledPackagesJson { get; set; } = "[]";
    public string DeployedUpdatesJson { get; set; } = "[]";
    public string PendingUpdatesJson { get; set; } = "[]";
    public DateTime CollectedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class AgentDiskHealth
{
    public Guid AgentId { get; set; }
    public Agent? Agent { get; set; }
    public string DisksJson { get; set; } = "[]";
    public DateTime CollectedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class AgentDiskAnalysis
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AgentId { get; set; }
    public Agent? Agent { get; set; }
    public string MountPoint { get; set; } = string.Empty;
    public DiskAnalysisStatus Status { get; set; } = DiskAnalysisStatus.Pending;
    public int MaxDepth { get; set; } = 4;
    public string? ErrorMessage { get; set; }
    public long TotalScannedBytes { get; set; }
    public long TotalFiles { get; set; }
    public long TotalDirectories { get; set; }
    public int SkippedDirectories { get; set; }
    public bool IsPartial { get; set; }
    public int DurationMs { get; set; }
    public string TreeJson { get; set; } = "{}";
    public string ExtensionsJson { get; set; } = "[]";
    public string LargestFilesJson { get; set; } = "[]";
    public DateTime RequestedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class AgentServicesSnapshot
{
    public Guid AgentId { get; set; }
    public Agent? Agent { get; set; }
    public OsPlatformType OsType { get; set; }
    public string ServicesJson { get; set; } = "[]";
    public string ScheduledTasksJson { get; set; } = "[]";
    public bool TaskHistoryEnabled { get; set; } = true;
    public DateTime CollectedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class AgentServiceLogRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AgentId { get; set; }
    public Agent? Agent { get; set; }
    public string ServiceName { get; set; } = string.Empty;
    public int MaxLines { get; set; } = 100;
    public string Status { get; set; } = "Pending";
    public string? ErrorMessage { get; set; }
    public string LogsJson { get; set; } = "[]";
    public DateTime RequestedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
