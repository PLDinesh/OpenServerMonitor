using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using OpenServerMonitor.Agent.Buffer;
using OpenServerMonitor.Agent.Services;
using OpenServerMonitor.Shared;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Agent.Collectors;

public interface ISystemLogCollector
{
    Task<List<SystemLogEntryDto>> CollectAsync(
        AgentRuntimeState state,
        ILocalMetricBuffer buffer,
        CancellationToken cancellationToken = default);
}

public static class JournaldParser
{
    public static (List<SystemLogEntryDto> Entries, string? LastCursor) ParseJsonLines(
        string output,
        SystemLogLevel minLevel,
        int maxEntries = Constants.MaxLogEntriesPerBatch)
    {
        var entries = new List<SystemLogEntryDto>();
        string? lastCursor = null;

        if (string.IsNullOrWhiteSpace(output))
            return (entries, lastCursor);

        foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (entries.Count >= maxEntries)
                break;

            try
            {
                using var doc = JsonDocument.Parse(rawLine);
                var root = doc.RootElement;

                if (root.TryGetProperty("__CURSOR", out var c) && c.ValueKind == JsonValueKind.String)
                    lastCursor = c.GetString();

                var level = SystemLogLevel.Information;
                if (root.TryGetProperty("PRIORITY", out var p))
                {
                    var prioStr = p.ValueKind == JsonValueKind.String ? p.GetString() : p.ToString();
                    if (int.TryParse(prioStr, out var prio))
                    {
                        level = prio switch
                        {
                            <= 2 => SystemLogLevel.Critical,
                            3 => SystemLogLevel.Error,
                            4 => SystemLogLevel.Warning,
                            _ => SystemLogLevel.Information
                        };
                    }
                }

                if (level > minLevel)
                    continue;

                var recordedAt = DateTime.UtcNow;
                if (root.TryGetProperty("__REALTIME_TIMESTAMP", out var ts))
                {
                    var tsStr = ts.ValueKind == JsonValueKind.String ? ts.GetString() : ts.ToString();
                    if (long.TryParse(tsStr, out var micros))
                    {
                        recordedAt = DateTimeOffset.UnixEpoch.AddTicks(micros * 10L).UtcDateTime;
                    }
                }

                var source = "";
                if (root.TryGetProperty("_SYSTEMD_UNIT", out var unit) && unit.ValueKind == JsonValueKind.String)
                    source = unit.GetString() ?? "";
                else if (root.TryGetProperty("SYSLOG_IDENTIFIER", out var ident) && ident.ValueKind == JsonValueKind.String)
                    source = ident.GetString() ?? "";

                var message = "";
                if (root.TryGetProperty("MESSAGE", out var msg))
                    message = msg.ValueKind == JsonValueKind.String ? msg.GetString() ?? "" : msg.GetRawText();

                entries.Add(new SystemLogEntryDto
                {
                    RecordedAtUtc = recordedAt,
                    Channel = "journald",
                    Source = SharedCollectorHelpers.Truncate(source, 256),
                    EventId = 0,
                    Level = level,
                    Message = SharedCollectorHelpers.Truncate(message, Constants.MaxLogMessageLength)
                });
            }
            catch
            {
                // Skip malformed JSON lines.
            }
        }

        return (entries, lastCursor);
    }

    public static int ToSyslogPriority(SystemLogLevel minLevel) => minLevel switch
    {
        SystemLogLevel.Critical => 2,
        SystemLogLevel.Error => 3,
        SystemLogLevel.Warning => 4,
        _ => 6
    };
}

/// <summary>
/// Strictly read-only Linux journald collector using journalctl --output=json with cursor bookmarking.
/// </summary>
public sealed class LinuxJournaldLogCollector(ILogger<LinuxJournaldLogCollector> logger) : ISystemLogCollector
{
    private const string CursorKey = "linux:journald";

    public async Task<List<SystemLogEntryDto>> CollectAsync(
        AgentRuntimeState state,
        ILocalMetricBuffer buffer,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var cursor = await buffer.GetLogCursorAsync(CursorKey, cancellationToken);
            var maxPrio = JournaldParser.ToSyslogPriority(state.MinLogLevel);
            var args = string.IsNullOrWhiteSpace(cursor)
                ? $"--output=json --no-pager --priority=0..{maxPrio} --since=\"-5 minutes\" -n {Constants.MaxLogEntriesPerBatch}"
                : $"--output=json --no-pager --priority=0..{maxPrio} --after-cursor=\"{cursor}\" -n {Constants.MaxLogEntriesPerBatch}";

            var psi = new ProcessStartInfo("journalctl", args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };

            using var proc = Process.Start(psi);
            if (proc is null) return [];

            var output = await proc.StandardOutput.ReadToEndAsync(cancellationToken);
            await proc.WaitForExitAsync(cancellationToken);
            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
                return [];

            var (entries, lastCursor) = JournaldParser.ParseJsonLines(output, state.MinLogLevel);
            if (!string.IsNullOrWhiteSpace(lastCursor))
                await buffer.SetLogCursorAsync(CursorKey, lastCursor, cancellationToken);

            return entries;
        }
        catch
        {
            // Silently ignore in containers or systems without journalctl.
            logger.LogTrace("journalctl unavailable; skipping system log collection.");
            return [];
        }
    }
}

/// <summary>
/// Strictly read-only Windows Event Log collector using EventLogReader with RecordId cursoring.
/// Defaults to System and Application channels (never touches Security unless explicitly configured).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsEventLogCollector(ILogger<WindowsEventLogCollector> logger) : ISystemLogCollector
{
    public async Task<List<SystemLogEntryDto>> CollectAsync(
        AgentRuntimeState state,
        ILocalMetricBuffer buffer,
        CancellationToken cancellationToken = default)
    {
        var results = new List<SystemLogEntryDto>();
        var maxWinLevel = (int)state.MinLogLevel;
        var channels = state.LogChannels.Count > 0 ? state.LogChannels : ["System", "Application"];

        foreach (var channel in channels)
        {
            if (results.Count >= Constants.MaxLogEntriesPerBatch)
                break;

            try
            {
                var cursorKey = $"win:{channel}";
                var lastRaw = await buffer.GetLogCursorAsync(cursorKey, cancellationToken);
                long.TryParse(lastRaw, out var lastRecordId);

                var queryStr = lastRecordId > 0
                    ? $"*[System[(Level>=1 and Level<={maxWinLevel}) and EventRecordID>{lastRecordId}]]"
                    : $"*[System[(Level>=1 and Level<={maxWinLevel}) and TimeCreated[timediff(@SystemTime) <= 300000]]]";

                var query = new EventLogQuery(channel, PathType.LogName, queryStr)
                {
                    ReverseDirection = false
                };

                long maxSeenId = lastRecordId;
                using var reader = new EventLogReader(query);
                while (results.Count < Constants.MaxLogEntriesPerBatch)
                {
                    using var evt = reader.ReadEvent();
                    if (evt is null) break;

                    if (evt.RecordId.HasValue && evt.RecordId.Value > maxSeenId)
                        maxSeenId = evt.RecordId.Value;

                    var level = (evt.Level ?? 4) switch
                    {
                        1 => SystemLogLevel.Critical,
                        2 => SystemLogLevel.Error,
                        3 => SystemLogLevel.Warning,
                        _ => SystemLogLevel.Information
                    };

                    string message;
                    try { message = evt.FormatDescription() ?? string.Empty; }
                    catch { message = string.Join(" ", evt.Properties.Select(p => p.Value?.ToString() ?? "")); }

                    results.Add(new SystemLogEntryDto
                    {
                        RecordedAtUtc = (evt.TimeCreated ?? DateTime.UtcNow).ToUniversalTime(),
                        Channel = channel,
                        Source = SharedCollectorHelpers.Truncate(evt.ProviderName, 256),
                        EventId = evt.Id,
                        Level = level,
                        Message = SharedCollectorHelpers.Truncate(message, Constants.MaxLogMessageLength)
                    });
                }

                if (maxSeenId > lastRecordId)
                    await buffer.SetLogCursorAsync(cursorKey, maxSeenId.ToString(), cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Unable to read Windows Event Log channel '{Channel}'", channel);
            }
        }

        return results;
    }
}
