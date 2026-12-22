namespace OpenServerMonitor.Shared.Models;

public enum OsPlatformType
{
    Unknown = 0,
    Linux = 1,
    Windows = 2
}

public enum AgentStatus
{
    Pending = 0,
    Online = 1,
    Warning = 2,
    Critical = 3,
    Offline = 4
}

public enum UserRole
{
    ReadOnly = 0,
    PowerUser = 1,
    Admin = 2
}

public enum AlertSeverity
{
    Info = 0,
    Warning = 1,
    Critical = 2,
    Resolved = 3
}

public enum NotificationChannel
{
    Browser = 0,
    GoogleChat = 1,
    Teams = 2,
    Email = 3
}

public enum SystemLogLevel
{
    Critical = 1,
    Error = 2,
    Warning = 3,
    Information = 4
}
