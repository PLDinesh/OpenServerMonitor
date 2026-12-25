using System.Text.Json;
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

        // Upsert latest hardware/software/update inventory when present (collected every ~6h)
        foreach (var env in batch.Where(e => e.Batch.SystemInfo is not null))
        {
            var info = env.Batch.SystemInfo!;
            var existing = await db.AgentSystemInventories.FirstOrDefaultAsync(x => x.AgentId == env.Batch.AgentId, ct);
            if (existing is null)
            {
                existing = new AgentSystemInventory { AgentId = env.Batch.AgentId };
                db.AgentSystemInventories.Add(existing);
            }
            existing.CpuModel = info.CpuModel.Length > 256 ? info.CpuModel[..256] : info.CpuModel;
            existing.PhysicalCores = info.PhysicalCores;
            existing.LogicalCores = info.LogicalCores;
            existing.OsName = info.OsName.Length > 256 ? info.OsName[..256] : info.OsName;
            existing.OsVersion = info.OsVersion.Length > 128 ? info.OsVersion[..128] : info.OsVersion;
            existing.KernelVersion = info.KernelVersion.Length > 128 ? info.KernelVersion[..128] : info.KernelVersion;
            existing.Architecture = info.Architecture.Length > 64 ? info.Architecture[..64] : info.Architecture;
            existing.UptimeSeconds = info.UptimeSeconds;
            existing.PackageManager = info.PackageManager.Length > 64 ? info.PackageManager[..64] : info.PackageManager;
            existing.InstalledPackagesJson = JsonSerializer.Serialize(info.InstalledPackages);
            existing.DeployedUpdatesJson = JsonSerializer.Serialize(info.DeployedUpdates);
            existing.PendingUpdatesJson = JsonSerializer.Serialize(info.PendingUpdates);
            existing.CollectedAtUtc = info.CollectedAtUtc.Kind == DateTimeKind.Utc
                ? info.CollectedAtUtc
                : DateTime.SpecifyKind(info.CollectedAtUtc, DateTimeKind.Utc);
            existing.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        // Upsert latest physical disk medium types & S.M.A.R.T. health when present (collected every ~15m)
        foreach (var env in batch.Where(e => e.Batch.PhysicalDisks is not null))
        {
            var disks = env.Batch.PhysicalDisks!;
            var existing = await db.AgentDiskHealths.FirstOrDefaultAsync(x => x.AgentId == env.Batch.AgentId, ct);
            if (existing is null)
            {
                existing = new AgentDiskHealth { AgentId = env.Batch.AgentId };
                db.AgentDiskHealths.Add(existing);
            }
            existing.DisksJson = JsonSerializer.Serialize(disks);
            var collected = disks.Count > 0 ? disks[0].CollectedAtUtc : env.Batch.RecordedAtUtc;
            existing.CollectedAtUtc = collected.Kind == DateTimeKind.Utc
                ? collected
                : DateTime.SpecifyKind(collected, DateTimeKind.Utc);
            existing.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        // Persist completed on-demand WinDirStat disk space analyses
        foreach (var env in batch.Where(e => e.Batch.DiskAnalysisResults is { Count: > 0 }))
        {
            foreach (var res in env.Batch.DiskAnalysisResults!)
            {
                var existing = await db.AgentDiskAnalyses
                    .FirstOrDefaultAsync(x => x.Id == res.ScanId || (x.AgentId == env.Batch.AgentId && x.MountPoint == res.MountPoint), ct);
                if (existing is null)
                {
                    existing = new AgentDiskAnalysis
                    {
                        Id = res.ScanId == Guid.Empty ? Guid.NewGuid() : res.ScanId,
                        AgentId = env.Batch.AgentId,
                        MountPoint = res.MountPoint.Length > 256 ? res.MountPoint[..256] : res.MountPoint,
                        RequestedAtUtc = res.StartedAtUtc.Kind == DateTimeKind.Utc
                            ? res.StartedAtUtc
                            : DateTime.SpecifyKind(res.StartedAtUtc, DateTimeKind.Utc)
                    };
                    db.AgentDiskAnalyses.Add(existing);
                }

                existing.Status = res.Status;
                existing.ErrorMessage = res.ErrorMessage is not null && res.ErrorMessage.Length > 1024
                    ? res.ErrorMessage[..1024]
                    : res.ErrorMessage;
                existing.TotalScannedBytes = res.TotalScannedBytes;
                existing.TotalFiles = res.TotalFiles;
                existing.TotalDirectories = res.TotalDirectories;
                existing.SkippedDirectories = res.SkippedDirectories;
                existing.IsPartial = res.IsPartial;
                existing.DurationMs = res.DurationMs;
                existing.TreeJson = res.RootNode is not null ? JsonSerializer.Serialize(res.RootNode) : "{}";
                existing.ExtensionsJson = JsonSerializer.Serialize(res.TopExtensions);
                existing.LargestFilesJson = JsonSerializer.Serialize(res.LargestFiles);
                existing.CompletedAtUtc = res.CompletedAtUtc.Kind == DateTimeKind.Utc
                    ? res.CompletedAtUtc
                    : DateTime.SpecifyKind(res.CompletedAtUtc, DateTimeKind.Utc);
                existing.UpdatedAtUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }
        }

        // Upsert latest services & scheduled tasks snapshot when present (collected every ~5m)
        foreach (var env in batch.Where(e => e.Batch.ServicesSnapshot is not null))
        {
            var snap = env.Batch.ServicesSnapshot!;
            var existing = await db.AgentServicesSnapshots.FirstOrDefaultAsync(x => x.AgentId == env.Batch.AgentId, ct);
            if (existing is null)
            {
                existing = new AgentServicesSnapshot { AgentId = env.Batch.AgentId };
                db.AgentServicesSnapshots.Add(existing);
            }
            existing.OsType = snap.OsType != OsPlatformType.Unknown ? snap.OsType : env.Batch.OsType;
            existing.ServicesJson = JsonSerializer.Serialize(snap.Services);
            existing.ScheduledTasksJson = JsonSerializer.Serialize(snap.ScheduledTasks);
            existing.TaskHistoryEnabled = snap.TaskHistoryEnabled;
            existing.CollectedAtUtc = snap.CollectedAtUtc.Kind == DateTimeKind.Utc
                ? snap.CollectedAtUtc
                : DateTime.SpecifyKind(snap.CollectedAtUtc, DateTimeKind.Utc);
            existing.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        // Persist completed on-demand per-service log fetches
        foreach (var env in batch.Where(e => e.Batch.ServiceLogResults is { Count: > 0 }))
        {
            foreach (var res in env.Batch.ServiceLogResults!)
            {
                var existing = await db.AgentServiceLogRequests
                    .FirstOrDefaultAsync(x => x.Id == res.RequestId || (x.AgentId == env.Batch.AgentId && x.ServiceName == res.ServiceName), ct);
                if (existing is null)
                {
                    existing = new AgentServiceLogRequest
                    {
                        Id = res.RequestId == Guid.Empty ? Guid.NewGuid() : res.RequestId,
                        AgentId = env.Batch.AgentId,
                        ServiceName = res.ServiceName.Length > 256 ? res.ServiceName[..256] : res.ServiceName,
                        RequestedAtUtc = res.CompletedAtUtc.Kind == DateTimeKind.Utc
                            ? res.CompletedAtUtc
                            : DateTime.SpecifyKind(res.CompletedAtUtc, DateTimeKind.Utc)
                    };
                    db.AgentServiceLogRequests.Add(existing);
                }
                existing.Status = res.Status;
                existing.ErrorMessage = res.ErrorMessage is not null && res.ErrorMessage.Length > 1024
                    ? res.ErrorMessage[..1024]
                    : res.ErrorMessage;
                existing.LogsJson = JsonSerializer.Serialize(res.Lines);
                existing.CompletedAtUtc = res.CompletedAtUtc.Kind == DateTimeKind.Utc
                    ? res.CompletedAtUtc
                    : DateTime.SpecifyKind(res.CompletedAtUtc, DateTimeKind.Utc);
                existing.UpdatedAtUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }
        }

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
