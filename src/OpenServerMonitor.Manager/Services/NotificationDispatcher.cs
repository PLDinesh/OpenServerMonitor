using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Npgsql;
using OpenServerMonitor.Data;
using OpenServerMonitor.Data.Entities;
using OpenServerMonitor.Shared;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Manager.Services;

public sealed record AlertTriggerCandidate(
    string RuleKey,
    AlertSeverity Severity,
    string Title,
    string Message,
    double? MetricValue,
    double? ThresholdValue);

public static class AlertEvaluationRules
{
    public static List<AlertTriggerCandidate> Evaluate(MetricBatchEnvelope env)
    {
        var alerts = new List<AlertTriggerCandidate>();
        var batch = env.Batch;

        if (batch.Cpu is not null && batch.Cpu.TotalPercent >= env.CpuThreshold)
        {
            alerts.Add(new AlertTriggerCandidate(
                "cpu_high",
                batch.Cpu.TotalPercent >= 95 ? AlertSeverity.Critical : AlertSeverity.Warning,
                $"High CPU on {env.DisplayName}",
                $"CPU usage is {batch.Cpu.TotalPercent:F1}% (threshold: {env.CpuThreshold:F1}%).",
                batch.Cpu.TotalPercent,
                env.CpuThreshold));
        }

        if (batch.Memory is not null && batch.Memory.UsedPercent >= env.MemoryThreshold)
        {
            alerts.Add(new AlertTriggerCandidate(
                "memory_high",
                batch.Memory.UsedPercent >= 95 ? AlertSeverity.Critical : AlertSeverity.Warning,
                $"High Memory on {env.DisplayName}",
                $"Memory usage is {batch.Memory.UsedPercent:F1}% (threshold: {env.MemoryThreshold:F1}%).",
                batch.Memory.UsedPercent,
                env.MemoryThreshold));
        }

        foreach (var disk in batch.Disks)
        {
            if (IsDiskExcluded(disk.MountPoint, env.ExcludedDisks))
                continue;

            if (disk.UsedPercent >= env.DiskThreshold)
            {
                alerts.Add(new AlertTriggerCandidate(
                    $"disk_high:{disk.MountPoint}",
                    disk.UsedPercent >= 95 ? AlertSeverity.Critical : AlertSeverity.Warning,
                    $"High Disk Usage on {env.DisplayName} ({disk.MountPoint})",
                    $"Disk {disk.MountPoint} is {disk.UsedPercent:F1}% full (threshold: {env.DiskThreshold:F1}%).",
                    disk.UsedPercent,
                    env.DiskThreshold));
            }
        }

        return alerts;
    }

    public static bool IsDiskExcluded(string mountPoint, IReadOnlyCollection<string> excludedDisks)
    {
        var norm = mountPoint.Trim().TrimEnd('\\', '/');
        return excludedDisks.Any(e =>
            !string.IsNullOrWhiteSpace(e) &&
            string.Equals(norm, e.Trim().TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));
    }
}

public static class NotificationThrottleHelper
{
    public static bool CanSend(DateTime? lastSentUtc, TimeSpan minWait, DateTime nowUtc)
        => lastSentUtc is null || (nowUtc - lastSentUtc.Value) >= minWait;

    public static string BuildGoogleChatThreadKey(Guid agentId, string ruleKey)
        => $"server-{agentId:N}-alert-{SanitizeKey(ruleKey)}";

    public static string BuildGoogleChatWebhookUrl(string baseWebhookUrl)
    {
        var separator = baseWebhookUrl.Contains('?') ? "&" : "?";
        return $"{baseWebhookUrl}{separator}messageReplyOption=REPLY_MESSAGE_FALLBACK_TO_NEW_THREAD";
    }

    private static string SanitizeKey(string key) =>
        new(key.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray());
}

public sealed class NotificationDispatcher(
    IServiceScopeFactory scopeFactory,
    IDataProtectionProvider dataProtectionProvider,
    IHttpClientFactory httpClientFactory,
    ILogger<NotificationDispatcher> logger)
{
    private readonly ConcurrentDictionary<string, DateTime> _lastSent = new();
    private readonly IDataProtector _protector = dataProtectionProvider.CreateProtector("OpenServerMonitor.Secrets");

    public async Task DispatchAlertAsync(
        AlertEvent alertEvent,
        Agent agent,
        CancellationToken ct)
    {
        var payload = new AlertNotificationPayload
        {
            AlertEventId = alertEvent.Id,
            AgentId = agent.Id,
            Hostname = agent.Hostname,
            DisplayName = agent.DisplayName,
            RuleKey = alertEvent.RuleKey,
            Severity = alertEvent.Severity,
            Title = alertEvent.Title,
            Message = alertEvent.Message,
            MetricValue = alertEvent.MetricValue,
            ThresholdValue = alertEvent.ThresholdValue,
            OccurredAtUtc = alertEvent.OccurredAtUtc,
            AgentStatus = agent.Status
        };

        // Always publish real-time browser alert via PostgreSQL NOTIFY
        await PublishPgNotifyAsync(payload, ct);

        var now = DateTime.UtcNow;

        // Google Chat webhook (1-min throttle, threaded)
        if (!string.IsNullOrWhiteSpace(agent.GoogleChatWebhookEncrypted))
        {
            var throttleKey = $"gchat:{agent.Id:N}:{alertEvent.RuleKey}";
            if (NotificationThrottleHelper.CanSend(_lastSent.TryGetValue(throttleKey, out var lg) ? lg : null, Constants.GoogleChatThrottle, now))
            {
                _lastSent[throttleKey] = now;
                await SendGoogleChatAsync(agent, alertEvent, payload, ct);
            }
        }

        // Microsoft Teams webhook (1-min throttle, Adaptive Card)
        if (!string.IsNullOrWhiteSpace(agent.TeamsWebhookEncrypted))
        {
            var throttleKey = $"teams:{agent.Id:N}:{alertEvent.RuleKey}";
            if (NotificationThrottleHelper.CanSend(_lastSent.TryGetValue(throttleKey, out var lt) ? lt : null, Constants.TeamsThrottle, now))
            {
                _lastSent[throttleKey] = now;
                await SendTeamsAsync(agent, alertEvent, payload, ct);
            }
        }

        // Email via SMTP (5-min throttle per server)
        if (agent.EmailAlertsEnabled && !string.IsNullOrWhiteSpace(agent.EmailRecipients))
        {
            var throttleKey = $"email:{agent.Id:N}";
            if (NotificationThrottleHelper.CanSend(_lastSent.TryGetValue(throttleKey, out var le) ? le : null, Constants.EmailThrottle, now))
            {
                _lastSent[throttleKey] = now;
                await SendEmailAsync(agent, alertEvent, payload, ct);
            }
        }
    }

    private async Task PublishPgNotifyAsync(AlertNotificationPayload payload, CancellationToken ct)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OpenServerMonitorDbContext>();
            var json = JsonSerializer.Serialize(payload);
            var conn = (NpgsqlConnection)db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open)
                await conn.OpenAsync(ct);

            await using var cmd = new NpgsqlCommand("SELECT pg_notify(@channel, @payload);", conn);
            cmd.Parameters.AddWithValue("channel", Constants.AlertNotifyChannel);
            cmd.Parameters.AddWithValue("payload", json);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to publish pg_notify alert event {AlertId}", payload.AlertEventId);
        }
    }

    private async Task SendGoogleChatAsync(Agent agent, AlertEvent alertEvent, AlertNotificationPayload payload, CancellationToken ct)
    {
        var threadKey = NotificationThrottleHelper.BuildGoogleChatThreadKey(agent.Id, alertEvent.RuleKey);
        var success = false;
        string? error = null;

        try
        {
            var baseUrl = _protector.Unprotect(agent.GoogleChatWebhookEncrypted!);
            var url = NotificationThrottleHelper.BuildGoogleChatWebhookUrl(baseUrl);
            var client = httpClientFactory.CreateClient("WebhookClient");

            var body = new
            {
                text = $"*[{payload.Severity}] {payload.Title}*\n{payload.Message}\nHost: `{payload.Hostname}` | Time: {payload.OccurredAtUtc:u}",
                thread = new { threadKey }
            };

            using var resp = await client.PostAsJsonAsync(url, body, ct);
            success = resp.IsSuccessStatusCode;
            if (!success) error = $"HTTP {(int)resp.StatusCode}";
        }
        catch (Exception ex)
        {
            error = ex.Message;
            logger.LogWarning(ex, "Failed to send Google Chat notification for agent {AgentId}", agent.Id);
        }

        await LogNotificationAsync(agent.Id, alertEvent.Id, alertEvent.RuleKey, NotificationChannel.GoogleChat, threadKey, success, error, ct);
    }

    private async Task SendTeamsAsync(Agent agent, AlertEvent alertEvent, AlertNotificationPayload payload, CancellationToken ct)
    {
        var success = false;
        string? error = null;

        try
        {
            var url = _protector.Unprotect(agent.TeamsWebhookEncrypted!);
            var client = httpClientFactory.CreateClient("WebhookClient");

            var adaptiveCard = new
            {
                type = "message",
                attachments = new[]
                {
                    new
                    {
                        contentType = "application/vnd.microsoft.card.adaptive",
                        content = new
                        {
                            type = "AdaptiveCard",
                            version = "1.4",
                            body = new object[]
                            {
                                new { type = "TextBlock", size = "Medium", weight = "Bolder", text = $"[{payload.Severity}] {payload.Title}" },
                                new { type = "TextBlock", wrap = true, text = payload.Message },
                                new
                                {
                                    type = "FactSet",
                                    facts = new[]
                                    {
                                        new { title = "Host", value = payload.Hostname },
                                        new { title = "Severity", value = payload.Severity.ToString() },
                                        new { title = "Timestamp", value = payload.OccurredAtUtc.ToString("u") }
                                    }
                                }
                            }
                        }
                    }
                }
            };

            using var resp = await client.PostAsJsonAsync(url, adaptiveCard, ct);
            success = resp.IsSuccessStatusCode;
            if (!success) error = $"HTTP {(int)resp.StatusCode}";
        }
        catch (Exception ex)
        {
            error = ex.Message;
            logger.LogWarning(ex, "Failed to send Teams notification for agent {AgentId}", agent.Id);
        }

        await LogNotificationAsync(agent.Id, alertEvent.Id, alertEvent.RuleKey, NotificationChannel.Teams, null, success, error, ct);
    }

    private async Task SendEmailAsync(Agent agent, AlertEvent alertEvent, AlertNotificationPayload payload, CancellationToken ct)
    {
        var success = false;
        string? error = null;

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OpenServerMonitorDbContext>();
            var smtp = await db.SmtpConfigurations.AsNoTracking().FirstOrDefaultAsync(ct);
            if (smtp is null || string.IsNullOrWhiteSpace(smtp.Host))
                return;

            var msg = new MimeMessage();
            msg.From.Add(new MailboxAddress(smtp.FromName, smtp.FromAddress));
            foreach (var rcpt in agent.EmailRecipients!.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                msg.To.Add(MailboxAddress.Parse(rcpt));
            }
            msg.Subject = $"[OpenServerMonitor] [{payload.Severity}] {payload.Title}";
            msg.Body = new TextPart("plain")
            {
                Text = $"{payload.Title}\n\n{payload.Message}\n\nHost: {payload.Hostname}\nSeverity: {payload.Severity}\nTime (UTC): {payload.OccurredAtUtc:u}"
            };

            using var client = new SmtpClient();
            var secureOpt = smtp.UseTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto;
            await client.ConnectAsync(smtp.Host, smtp.Port, secureOpt, ct);
            if (!string.IsNullOrWhiteSpace(smtp.Username) && !string.IsNullOrWhiteSpace(smtp.PasswordEncrypted))
            {
                var password = _protector.Unprotect(smtp.PasswordEncrypted);
                await client.AuthenticateAsync(smtp.Username, password, ct);
            }
            await client.SendAsync(new MailKit.SendRequest(msg), ct);
            await client.DisconnectAsync(true, ct);
            success = true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            logger.LogWarning(ex, "Failed to send Email notification for agent {AgentId}", agent.Id);
        }

        await LogNotificationAsync(agent.Id, alertEvent.Id, alertEvent.RuleKey, NotificationChannel.Email, null, success, error, ct);
    }

    private async Task LogNotificationAsync(
        Guid agentId, Guid alertEventId, string ruleKey, NotificationChannel channel, string? threadKey, bool success, string? error, CancellationToken ct)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OpenServerMonitorDbContext>();
            db.NotificationLogs.Add(new NotificationLog
            {
                AgentId = agentId,
                AlertEventId = alertEventId,
                RuleKey = ruleKey,
                Channel = channel,
                ExternalThreadKey = threadKey,
                SentAtUtc = DateTime.UtcNow,
                Success = success,
                ErrorMessage = error
            });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to write NotificationLog");
        }
    }
}
