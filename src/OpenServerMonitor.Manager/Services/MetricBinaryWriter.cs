using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using OpenServerMonitor.Data;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Manager.Services;

/// <summary>
/// Tracks Agent LastSeenUtc in memory to avoid write-amplification on the agents table (ADR-003).
/// </summary>
public sealed class AgentLastSeenTracker
{
    private readonly ConcurrentDictionary<Guid, (DateTime LastSeenUtc, string? Hostname, string? OsVersion, string? Arch, string? AgentVersion, OsPlatformType OsType, string? AwsId, string? AwsRegion, string? AwsType)> _updates = new();

    public void Record(MetricBatchDto batch, DateTime receivedAtUtc)
    {
        _updates[batch.AgentId] = (
            receivedAtUtc,
            batch.Hostname,
            batch.OsVersion,
            batch.Architecture,
            batch.AgentVersion,
            batch.OsType,
            batch.AwsInstanceId,
            batch.AwsRegion,
            batch.AwsInstanceType);
    }

    public async Task FlushAsync(IServiceScopeFactory scopeFactory, CancellationToken ct)
    {
        if (_updates.IsEmpty) return;

        var snapshot = new List<(Guid Id, DateTime LastSeenUtc, string? Hostname, string? OsVersion, string? Arch, string? AgentVersion, OsPlatformType OsType, string? AwsId, string? AwsRegion, string? AwsType)>();
        foreach (var key in _updates.Keys)
        {
            if (_updates.TryRemove(key, out var val))
            {
                snapshot.Add((key, val.LastSeenUtc, val.Hostname, val.OsVersion, val.Arch, val.AgentVersion, val.OsType, val.AwsId, val.AwsRegion, val.AwsType));
            }
        }

        if (snapshot.Count == 0) return;

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OpenServerMonitorDbContext>();

        foreach (var item in snapshot)
        {
            await db.Agents
                .Where(a => a.Id == item.Id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.LastSeenUtc, item.LastSeenUtc)
                    .SetProperty(a => a.Status, a => a.Status == AgentStatus.Pending || a.Status == AgentStatus.Offline ? AgentStatus.Online : a.Status)
                    .SetProperty(a => a.OsType, a => item.OsType != OsPlatformType.Unknown ? item.OsType : a.OsType)
                    .SetProperty(a => a.OsVersion, a => item.OsVersion ?? a.OsVersion)
                    .SetProperty(a => a.Architecture, a => item.Arch ?? a.Architecture)
                    .SetProperty(a => a.AgentVersion, a => item.AgentVersion ?? a.AgentVersion)
                    .SetProperty(a => a.AwsInstanceId, a => item.AwsId ?? a.AwsInstanceId)
                    .SetProperty(a => a.AwsRegion, a => item.AwsRegion ?? a.AwsRegion)
                    .SetProperty(a => a.AwsInstanceType, a => item.AwsType ?? a.AwsInstanceType), ct);
        }
    }
}

/// <summary>
/// High-throughput PostgreSQL binary COPY writer for time-series metric tables (ADR-003).
/// </summary>
public static class MetricBinaryWriter
{
    public static async Task WriteBatchesAsync(
        NpgsqlConnection conn,
        IReadOnlyList<MetricBatchEnvelope> envelopes,
        CancellationToken ct)
    {
        if (envelopes.Count == 0) return;

        await WriteCpuAsync(conn, envelopes, ct);
        await WriteMemoryAsync(conn, envelopes, ct);
        await WriteDisksAsync(conn, envelopes, ct);
        await WriteProcessesAsync(conn, envelopes, ct);
        await WriteSessionsAsync(conn, envelopes, ct);
        await WriteNetworkAsync(conn, envelopes, ct);
        await WriteSystemLogsAsync(conn, envelopes, ct);
    }

    private static async Task WriteCpuAsync(NpgsqlConnection conn, IReadOnlyList<MetricBatchEnvelope> envelopes, CancellationToken ct)
    {
        var items = envelopes.Where(e => e.Batch.Cpu is not null).ToList();
        if (items.Count == 0) return;

        await using var writer = await conn.BeginBinaryImportAsync(
            "COPY cpu_metrics (agent_id, recorded_at_utc, total_percent, user_percent, system_percent, io_wait_percent, idle_percent, per_core_percent_json, load_average_1m, load_average_5m, load_average_15m, core_count) FROM STDIN (FORMAT BINARY)", ct);

        foreach (var env in items)
        {
            var c = env.Batch.Cpu!;
            await writer.StartRowAsync(ct);
            await writer.WriteAsync(env.Batch.AgentId, NpgsqlDbType.Uuid, ct);
            await writer.WriteAsync(EnsureUtc(env.Batch.RecordedAtUtc), NpgsqlDbType.TimestampTz, ct);
            await writer.WriteAsync(c.TotalPercent, NpgsqlDbType.Double, ct);
            await writer.WriteAsync(c.UserPercent, NpgsqlDbType.Double, ct);
            await writer.WriteAsync(c.SystemPercent, NpgsqlDbType.Double, ct);
            await writer.WriteAsync(c.IoWaitPercent, NpgsqlDbType.Double, ct);
            await writer.WriteAsync(c.IdlePercent, NpgsqlDbType.Double, ct);
            await writer.WriteAsync(JsonSerializer.Serialize(c.PerCorePercent), NpgsqlDbType.Text, ct);
            if (c.LoadAverage1m.HasValue) await writer.WriteAsync(c.LoadAverage1m.Value, NpgsqlDbType.Double, ct); else await writer.WriteNullAsync(ct);
            if (c.LoadAverage5m.HasValue) await writer.WriteAsync(c.LoadAverage5m.Value, NpgsqlDbType.Double, ct); else await writer.WriteNullAsync(ct);
            if (c.LoadAverage15m.HasValue) await writer.WriteAsync(c.LoadAverage15m.Value, NpgsqlDbType.Double, ct); else await writer.WriteNullAsync(ct);
            await writer.WriteAsync(c.CoreCount, NpgsqlDbType.Integer, ct);
        }
        await writer.CompleteAsync(ct);
    }

    private static async Task WriteMemoryAsync(NpgsqlConnection conn, IReadOnlyList<MetricBatchEnvelope> envelopes, CancellationToken ct)
    {
        var items = envelopes.Where(e => e.Batch.Memory is not null).ToList();
        if (items.Count == 0) return;

        await using var writer = await conn.BeginBinaryImportAsync(
            "COPY memory_metrics (agent_id, recorded_at_utc, total_bytes, used_bytes, available_bytes, cached_bytes, buffers_bytes, used_percent, swap_total_bytes, swap_used_bytes, swap_used_percent) FROM STDIN (FORMAT BINARY)", ct);

        foreach (var env in items)
        {
            var m = env.Batch.Memory!;
            await writer.StartRowAsync(ct);
            await writer.WriteAsync(env.Batch.AgentId, NpgsqlDbType.Uuid, ct);
            await writer.WriteAsync(EnsureUtc(env.Batch.RecordedAtUtc), NpgsqlDbType.TimestampTz, ct);
            await writer.WriteAsync(m.TotalBytes, NpgsqlDbType.Bigint, ct);
            await writer.WriteAsync(m.UsedBytes, NpgsqlDbType.Bigint, ct);
            await writer.WriteAsync(m.AvailableBytes, NpgsqlDbType.Bigint, ct);
            await writer.WriteAsync(m.CachedBytes, NpgsqlDbType.Bigint, ct);
            await writer.WriteAsync(m.BuffersBytes, NpgsqlDbType.Bigint, ct);
            await writer.WriteAsync(m.UsedPercent, NpgsqlDbType.Double, ct);
            await writer.WriteAsync(m.SwapTotalBytes, NpgsqlDbType.Bigint, ct);
            await writer.WriteAsync(m.SwapUsedBytes, NpgsqlDbType.Bigint, ct);
            await writer.WriteAsync(m.SwapUsedPercent, NpgsqlDbType.Double, ct);
        }
        await writer.CompleteAsync(ct);
    }

    private static async Task WriteDisksAsync(NpgsqlConnection conn, IReadOnlyList<MetricBatchEnvelope> envelopes, CancellationToken ct)
    {
        var hasAny = envelopes.Any(e => e.Batch.Disks.Count > 0);
        if (!hasAny) return;

        await using var writer = await conn.BeginBinaryImportAsync(
            "COPY disk_metrics (agent_id, recorded_at_utc, mount_point, filesystem, total_bytes, used_bytes, free_bytes, used_percent, read_iops, write_iops, read_bytes_per_sec, write_bytes_per_sec) FROM STDIN (FORMAT BINARY)", ct);

        foreach (var env in envelopes)
        {
            var ts = EnsureUtc(env.Batch.RecordedAtUtc);
            foreach (var d in env.Batch.Disks)
            {
                await writer.StartRowAsync(ct);
                await writer.WriteAsync(env.Batch.AgentId, NpgsqlDbType.Uuid, ct);
                await writer.WriteAsync(ts, NpgsqlDbType.TimestampTz, ct);
                await writer.WriteAsync(Trim(d.MountPoint, 256), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(Trim(d.Filesystem, 128), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(d.TotalBytes, NpgsqlDbType.Bigint, ct);
                await writer.WriteAsync(d.UsedBytes, NpgsqlDbType.Bigint, ct);
                await writer.WriteAsync(d.FreeBytes, NpgsqlDbType.Bigint, ct);
                await writer.WriteAsync(d.UsedPercent, NpgsqlDbType.Double, ct);
                await writer.WriteAsync(d.ReadIops, NpgsqlDbType.Double, ct);
                await writer.WriteAsync(d.WriteIops, NpgsqlDbType.Double, ct);
                await writer.WriteAsync(d.ReadBytesPerSec, NpgsqlDbType.Double, ct);
                await writer.WriteAsync(d.WriteBytesPerSec, NpgsqlDbType.Double, ct);
            }
        }
        await writer.CompleteAsync(ct);
    }

    private static async Task WriteProcessesAsync(NpgsqlConnection conn, IReadOnlyList<MetricBatchEnvelope> envelopes, CancellationToken ct)
    {
        var hasAny = envelopes.Any(e => e.Batch.Processes.Count > 0);
        if (!hasAny) return;

        await using var writer = await conn.BeginBinaryImportAsync(
            "COPY process_metrics (agent_id, recorded_at_utc, pid, name, username, state, cpu_percent, working_set_bytes, private_bytes, command_line, thread_count) FROM STDIN (FORMAT BINARY)", ct);

        foreach (var env in envelopes)
        {
            var ts = EnsureUtc(env.Batch.RecordedAtUtc);
            foreach (var p in env.Batch.Processes)
            {
                await writer.StartRowAsync(ct);
                await writer.WriteAsync(env.Batch.AgentId, NpgsqlDbType.Uuid, ct);
                await writer.WriteAsync(ts, NpgsqlDbType.TimestampTz, ct);
                await writer.WriteAsync(p.Pid, NpgsqlDbType.Integer, ct);
                await writer.WriteAsync(Trim(p.Name, 256), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(Trim(p.Username, 128), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(Trim(p.State, 64), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(p.CpuPercent, NpgsqlDbType.Double, ct);
                await writer.WriteAsync(p.WorkingSetBytes, NpgsqlDbType.Bigint, ct);
                await writer.WriteAsync(p.PrivateBytes, NpgsqlDbType.Bigint, ct);
                await writer.WriteAsync(Trim(p.CommandLine, 512), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(p.ThreadCount, NpgsqlDbType.Integer, ct);
            }
        }
        await writer.CompleteAsync(ct);
    }

    private static async Task WriteSessionsAsync(NpgsqlConnection conn, IReadOnlyList<MetricBatchEnvelope> envelopes, CancellationToken ct)
    {
        var hasAny = envelopes.Any(e => e.Batch.Sessions.Count > 0);
        if (!hasAny) return;

        await using var writer = await conn.BeginBinaryImportAsync(
            "COPY session_metrics (agent_id, recorded_at_utc, session_id, username, session_type, client_host, state, logon_time_utc) FROM STDIN (FORMAT BINARY)", ct);

        foreach (var env in envelopes)
        {
            var ts = EnsureUtc(env.Batch.RecordedAtUtc);
            foreach (var s in env.Batch.Sessions)
            {
                await writer.StartRowAsync(ct);
                await writer.WriteAsync(env.Batch.AgentId, NpgsqlDbType.Uuid, ct);
                await writer.WriteAsync(ts, NpgsqlDbType.TimestampTz, ct);
                await writer.WriteAsync(Trim(s.SessionId, 128), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(Trim(s.Username, 128), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(Trim(s.SessionType, 64), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(Trim(s.ClientHost, 256), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(Trim(s.State, 64), NpgsqlDbType.Varchar, ct);
                if (s.LogonTimeUtc.HasValue) await writer.WriteAsync(EnsureUtc(s.LogonTimeUtc.Value), NpgsqlDbType.TimestampTz, ct); else await writer.WriteNullAsync(ct);
            }
        }
        await writer.CompleteAsync(ct);
    }

    private static async Task WriteNetworkAsync(NpgsqlConnection conn, IReadOnlyList<MetricBatchEnvelope> envelopes, CancellationToken ct)
    {
        var hasAny = envelopes.Any(e => e.Batch.NetworkInterfaces.Count > 0);
        if (!hasAny) return;

        await using var writer = await conn.BeginBinaryImportAsync(
            "COPY network_metrics (agent_id, recorded_at_utc, interface_name, mac_address, ipv4_addresses, ipv6_addresses, link_speed_mbps, status, rx_bytes_per_sec, tx_bytes_per_sec, rx_packets_per_sec, tx_packets_per_sec, rx_errors, tx_errors, rx_drops, tx_drops) FROM STDIN (FORMAT BINARY)", ct);

        foreach (var env in envelopes)
        {
            var ts = EnsureUtc(env.Batch.RecordedAtUtc);
            foreach (var n in env.Batch.NetworkInterfaces)
            {
                await writer.StartRowAsync(ct);
                await writer.WriteAsync(env.Batch.AgentId, NpgsqlDbType.Uuid, ct);
                await writer.WriteAsync(ts, NpgsqlDbType.TimestampTz, ct);
                await writer.WriteAsync(Trim(n.InterfaceName, 128), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(Trim(n.MacAddress, 64), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(Trim(n.Ipv4Addresses, 512), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(Trim(n.Ipv6Addresses, 512), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(n.LinkSpeedMbps, NpgsqlDbType.Bigint, ct);
                await writer.WriteAsync(Trim(n.Status, 64), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(n.RxBytesPerSec, NpgsqlDbType.Double, ct);
                await writer.WriteAsync(n.TxBytesPerSec, NpgsqlDbType.Double, ct);
                await writer.WriteAsync(n.RxPacketsPerSec, NpgsqlDbType.Double, ct);
                await writer.WriteAsync(n.TxPacketsPerSec, NpgsqlDbType.Double, ct);
                await writer.WriteAsync(n.RxErrors, NpgsqlDbType.Bigint, ct);
                await writer.WriteAsync(n.TxErrors, NpgsqlDbType.Bigint, ct);
                await writer.WriteAsync(n.RxDrops, NpgsqlDbType.Bigint, ct);
                await writer.WriteAsync(n.TxDrops, NpgsqlDbType.Bigint, ct);
            }
        }
        await writer.CompleteAsync(ct);
    }

    private static async Task WriteSystemLogsAsync(NpgsqlConnection conn, IReadOnlyList<MetricBatchEnvelope> envelopes, CancellationToken ct)
    {
        var hasAny = envelopes.Any(e => e.Batch.SystemLogs.Count > 0);
        if (!hasAny) return;

        await using var writer = await conn.BeginBinaryImportAsync(
            "COPY system_log_entries (agent_id, recorded_at_utc, channel, source, event_id, level, message) FROM STDIN (FORMAT BINARY)", ct);

        foreach (var env in envelopes)
        {
            foreach (var log in env.Batch.SystemLogs)
            {
                await writer.StartRowAsync(ct);
                await writer.WriteAsync(env.Batch.AgentId, NpgsqlDbType.Uuid, ct);
                await writer.WriteAsync(EnsureUtc(log.RecordedAtUtc), NpgsqlDbType.TimestampTz, ct);
                await writer.WriteAsync(Trim(log.Channel, 128), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(Trim(log.Source, 256), NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(log.EventId, NpgsqlDbType.Integer, ct);
                await writer.WriteAsync((int)log.Level, NpgsqlDbType.Integer, ct);
                await writer.WriteAsync(Trim(log.Message, OpenServerMonitor.Shared.Constants.MaxLogMessageLength), NpgsqlDbType.Text, ct);
            }
        }
        await writer.CompleteAsync(ct);
    }

    private static DateTime EnsureUtc(DateTime dt) =>
        dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Utc);

    private static string Trim(string? value, int maxLen) =>
        string.IsNullOrEmpty(value) ? string.Empty : (value.Length <= maxLen ? value : value[..maxLen]);
}
