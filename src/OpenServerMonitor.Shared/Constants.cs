namespace OpenServerMonitor.Shared;

public static class Constants
{
    public const string ApplicationName = "OpenServerMonitor";

    // HTTP Headers for Ed25519 agent authentication
    public const string HeaderAgentId = "X-Agent-Id";
    public const string HeaderTimestamp = "X-Timestamp";
    public const string HeaderSignature = "X-Signature";

    // Security / Replay window
    public const int SignatureReplayWindowSeconds = 60;

    // PostgreSQL LISTEN/NOTIFY channel for real-time browser alerts
    public const string AlertNotifyChannel = "openservermonitor_alerts";

    // Defaults
    public const int DefaultCollectionIntervalSeconds = 15;
    public const int DefaultRetentionHours = 48;
    public const double DefaultCpuAlertThreshold = 90.0;
    public const double DefaultMemoryAlertThreshold = 90.0;
    public const double DefaultDiskAlertThreshold = 85.0;

    // Notification throttles
    public static readonly TimeSpan GoogleChatThrottle = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan TeamsThrottle = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan EmailThrottle = TimeSpan.FromMinutes(5);

    // Roles
    public const string RoleReadOnly = "ReadOnly";
    public const string RolePowerUser = "PowerUser";
    public const string RoleAdmin = "Admin";

    // Default admin
    public const string DefaultAdminEmail = "admin@localhost";

    // Policy names
    public const string PolicyReadOnly = "RequireReadOnly";
    public const string PolicyPowerUser = "RequirePowerUser";
    public const string PolicyAdmin = "RequireAdmin";

    // Limits
    public const int MaxProcessesPerSnapshot = 150;
    public const int MaxCommandLineLength = 512;
    public const int MaxLogEntriesPerBatch = 100;
    public const int MaxLogMessageLength = 2048;
}
