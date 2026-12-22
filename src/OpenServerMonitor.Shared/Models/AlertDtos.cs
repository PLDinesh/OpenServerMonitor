namespace OpenServerMonitor.Shared.Models;

public sealed class AlertNotificationPayload
{
    public Guid AlertEventId { get; set; }
    public Guid AgentId { get; set; }
    public string Hostname { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string RuleKey { get; set; } = string.Empty;
    public AlertSeverity Severity { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public double? MetricValue { get; set; }
    public double? ThresholdValue { get; set; }
    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;
    public AgentStatus AgentStatus { get; set; }
}
