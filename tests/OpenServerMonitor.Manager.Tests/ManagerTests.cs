using OpenServerMonitor.Manager.Services;
using OpenServerMonitor.Shared;
using OpenServerMonitor.Shared.Models;
using Xunit;

namespace OpenServerMonitor.Manager.Tests;

public sealed class ManagerTests
{
    [Fact]
    public void AlertEvaluationRules_TriggersCpuMemoryAndNonExcludedDisk()
    {
        var batch = new MetricBatchDto
        {
            AgentId = Guid.NewGuid(),
            Cpu = new CpuMetricDto { TotalPercent = 96.2 },
            Memory = new MemoryMetricDto { UsedPercent = 91.0 },
            Disks =
            [
                new DiskMetricDto { MountPoint = "/", UsedPercent = 88.5 },
                new DiskMetricDto { MountPoint = "/tmp", UsedPercent = 99.0 }
            ]
        };

        var env = new MetricBatchEnvelope(
            batch, DateTime.UtcNow, "host-1", "Host 1",
            CpuThreshold: 90, MemoryThreshold: 90, DiskThreshold: 85,
            ExcludedDisks: ["/tmp"],
            null, null, false, null);

        var alerts = AlertEvaluationRules.Evaluate(env);

        Assert.Equal(3, alerts.Count);
        Assert.Contains(alerts, a => a.RuleKey == "cpu_high" && a.Severity == AlertSeverity.Critical);
        Assert.Contains(alerts, a => a.RuleKey == "memory_high" && a.Severity == AlertSeverity.Warning);
        Assert.Contains(alerts, a => a.RuleKey == "disk_high:/" && a.Severity == AlertSeverity.Warning);
        Assert.DoesNotContain(alerts, a => a.RuleKey.Contains("/tmp"));
    }

    [Fact]
    public void NotificationThrottleHelper_EnforcesExactIntervals()
    {
        var now = DateTime.UtcNow;

        Assert.True(NotificationThrottleHelper.CanSend(null, Constants.GoogleChatThrottle, now));
        Assert.False(NotificationThrottleHelper.CanSend(now.AddSeconds(-30), Constants.GoogleChatThrottle, now));
        Assert.True(NotificationThrottleHelper.CanSend(now.AddSeconds(-61), Constants.GoogleChatThrottle, now));

        Assert.False(NotificationThrottleHelper.CanSend(now.AddMinutes(-3), Constants.EmailThrottle, now));
        Assert.True(NotificationThrottleHelper.CanSend(now.AddMinutes(-5), Constants.EmailThrottle, now));
    }

    [Fact]
    public void BuildGoogleChatWebhookUrl_AppendsReplyOptionCorrectly()
    {
        var plain = NotificationThrottleHelper.BuildGoogleChatWebhookUrl("https://chat.googleapis.com/v1/spaces/abc/messages");
        Assert.Contains("?messageReplyOption=REPLY_MESSAGE_FALLBACK_TO_NEW_THREAD", plain);

        var withQuery = NotificationThrottleHelper.BuildGoogleChatWebhookUrl("https://chat.googleapis.com/v1/spaces/abc/messages?key=1&token=2");
        Assert.Contains("&messageReplyOption=REPLY_MESSAGE_FALLBACK_TO_NEW_THREAD", withQuery);
    }

    [Fact]
    public void BuildGoogleChatThreadKey_IsDeterministicAndSanitized()
    {
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var key1 = NotificationThrottleHelper.BuildGoogleChatThreadKey(id, "disk_high:/var/log");
        var key2 = NotificationThrottleHelper.BuildGoogleChatThreadKey(id, "disk_high:/var/log");

        Assert.Equal(key1, key2);
        Assert.DoesNotContain("/", key1);
        Assert.DoesNotContain(":", key1);
    }
}
