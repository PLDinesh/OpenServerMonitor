using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using OpenServerMonitor.Data;
using OpenServerMonitor.Data.Entities;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Manager.Services;

public sealed class MetricIngestionWorker(
    int workerId,
    IngestionChannelService channel,
    NotificationDispatcher notifier,
    IServiceScopeFactory scopeFactory,
    IOptions<ManagerOptions> options,
    ILogger<MetricIngestionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var maxBatch = Math.Max(10, options.Value.MaxWriteBatchSize);
        var flushInterval = TimeSpan.FromMilliseconds(Math.Max(100, options.Value.WriteFlushIntervalMs));
        var buffer = new List<MetricBatchEnvelope>(maxBatch);

        logger.LogInformation("MetricIngestionWorker #{WorkerId} started", workerId);

        while (!stoppingToken.IsCancellationRequested)
        {
            buffer.Clear();
            try
            {
                // Block until at least one item arrives
                if (!await channel.Reader.WaitToReadAsync(stoppingToken))
                    break;

                var deadline = DateTime.UtcNow + flushInterval;
                while (buffer.Count < maxBatch && channel.Reader.TryRead(out var env))
                {
                    buffer.Add(env);
                    if (DateTime.UtcNow >= deadline) break;
                }

                if (buffer.Count == 0) continue;
                channel.MarkDequeued(buffer.Count);

                await PersistAndEvaluateAsync(buffer, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "MetricIngestionWorker #{WorkerId} failed processing {Count} envelopes", workerId, buffer.Count);
                await Task.Delay(500, stoppingToken);
            }
        }
    }

    private async Task PersistAndEvaluateAsync(List<MetricBatchEnvelope> batch, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenServerMonitorDbContext>();

        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await conn.OpenAsync(ct);

        await MetricBinaryWriter.WriteBatchesAsync(conn, batch, ct);

        foreach (var env in batch)
        {
            var candidates = AlertEvaluationRules.Evaluate(env);
            if (candidates.Count == 0) continue;

            var agent = await db.Agents.FirstOrDefaultAsync(a => a.Id == env.Batch.AgentId, ct);
            if (agent is null) continue;

            foreach (var c in candidates)
            {
                var alertEvent = new AlertEvent
                {
                    AgentId = agent.Id,
                    RuleKey = c.RuleKey,
                    Severity = c.Severity,
                    Title = c.Title,
                    Message = c.Message,
                    MetricValue = c.MetricValue,
                    ThresholdValue = c.ThresholdValue,
                    OccurredAtUtc = DateTime.UtcNow
                };
                db.AlertEvents.Add(alertEvent);

                if (c.Severity == AlertSeverity.Critical)
                    agent.Status = AgentStatus.Critical;
                else if (c.Severity == AlertSeverity.Warning && agent.Status != AgentStatus.Critical)
                    agent.Status = AgentStatus.Warning;

                await db.SaveChangesAsync(ct);
                await notifier.DispatchAlertAsync(alertEvent, agent, ct);
            }
        }
    }
}

public sealed class AgentLastSeenFlusherWorker(
    AgentLastSeenTracker tracker,
    IServiceScopeFactory scopeFactory,
    IOptions<ManagerOptions> options,
    ILogger<AgentLastSeenFlusherWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(2, options.Value.LastSeenFlushSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(interval, stoppingToken);
            try
            {
                await tracker.FlushAsync(scopeFactory, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed flushing Agent LastSeenUtc updates");
            }
        }
    }
}

public sealed class HeartbeatMonitorWorker(
    IServiceScopeFactory scopeFactory,
    NotificationDispatcher notifier,
    IOptions<ManagerOptions> options,
    ILogger<HeartbeatMonitorWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(10, options.Value.HeartbeatCheckSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(interval, stoppingToken);
            try
            {
                await CheckOfflineAgentsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error in HeartbeatMonitorWorker");
            }
        }
    }

    private async Task CheckOfflineAgentsAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenServerMonitorDbContext>();

        var now = DateTime.UtcNow;
        var activeAgents = await db.Agents
            .Where(a => a.IsActive && a.LastSeenUtc != null && a.Status != AgentStatus.Offline)
            .ToListAsync(ct);

        foreach (var agent in activeAgents)
        {
            var timeout = TimeSpan.FromSeconds(Math.Max(45, agent.CollectionIntervalSeconds * 3));
            if (now - agent.LastSeenUtc!.Value > timeout)
            {
                agent.Status = AgentStatus.Offline;
                var alert = new AlertEvent
                {
                    AgentId = agent.Id,
                    RuleKey = "server_offline",
                    Severity = AlertSeverity.Critical,
                    Title = $"Server Offline: {agent.DisplayName}",
                    Message = $"No metrics received from {agent.Hostname} since {agent.LastSeenUtc:u} (timeout: {timeout.TotalSeconds:F0}s).",
                    OccurredAtUtc = now
                };
                db.AlertEvents.Add(alert);
                await db.SaveChangesAsync(ct);
                await notifier.DispatchAlertAsync(alert, agent, ct);
            }
        }
    }
}

public sealed class PartitionMaintenanceWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<ManagerOptions> options,
    ILogger<PartitionMaintenanceWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<OpenServerMonitorDbContext>();
                await PartitionSqlHelper.EnsureSchemaAndPartitionsAsync(db, options.Value.PartitionDaysAhead, stoppingToken);
                var dropped = await PartitionSqlHelper.DropExpiredPartitionsAsync(db, options.Value.PartitionRetentionDays, stoppingToken);
                if (dropped > 0)
                    logger.LogInformation("Dropped {Count} expired metric partitions", dropped);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Partition maintenance failed");
            }

            await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
        }
    }
}
