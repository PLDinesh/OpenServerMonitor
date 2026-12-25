using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Agent.Collectors;

public interface IServiceCollector
{
    Task<ServicesSnapshotDto> CollectAsync(CancellationToken cancellationToken = default);
    Task<ServiceLogResultDto> FetchServiceLogsAsync(ServiceLogCommandDto command, CancellationToken cancellationToken = default);
}

public static partial class ServiceParsers
{
    [GeneratedRegex(@"^[a-zA-Z0-9@._:\- ]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeNameRegex();

    public static bool IsValidUnitOrServiceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 256) return false;
        if (name.Contains("..", StringComparison.Ordinal)) return false;
        return SafeNameRegex().IsMatch(name);
    }

    public static string DescribeTaskResult(long? code)
    {
        if (!code.HasValue) return "—";
        var raw = code.Value;
        var unsigned = unchecked((uint)raw);
        return unsigned switch
        {
            0x0 => "0x0 (Success)",
            0x1 => "0x1 (Incorrect Function)",
            0x2 => "0x2 (File Not Found)",
            0x41300 => "0x41300 (Ready)",
            0x41301 => "0x41301 (Currently Running)",
            0x41302 => "0x41302 (Disabled)",
            0x41303 => "0x41303 (Not Yet Run)",
            0x41304 => "0x41304 (No More Runs)",
            0x41306 => "0x41306 (Terminated by User)",
            0x80070005 => "0x80070005 (Access Denied)",
            0x80070002 => "0x80070002 (File Not Found)",
            0x8007042B => "0x8007042B (Process Terminated Unexpectedly)",
            0xC000013A => "0xC000013A (Terminated by Ctrl+C)",
            _ => $"0x{unsigned:X}"
        };
    }

    public static Dictionary<string, string> ParseSystemctlUnitFiles(string output)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(output)) return map;

        foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var tokens = rawLine.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 2)
                map[tokens[0]] = tokens[1];
        }
        return map;
    }

    public static List<ServiceItemDto> ParseSystemctlUnitsJson(string json, Dictionary<string, string>? unitFileStates = null)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];

            var results = new List<ServiceItemDto>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var unit = GetString(item, "unit");
                if (string.IsNullOrWhiteSpace(unit)) continue;

                var active = GetString(item, "active");
                var sub = GetString(item, "sub");
                var desc = GetString(item, "description");
                var startup = unitFileStates is not null && unitFileStates.TryGetValue(unit, out var st) ? st : "";
                var isFailed = active.Equals("failed", StringComparison.OrdinalIgnoreCase) ||
                               sub.Equals("failed", StringComparison.OrdinalIgnoreCase);

                results.Add(new ServiceItemDto
                {
                    Name = unit,
                    DisplayName = unit,
                    Description = desc,
                    Status = active,
                    SubState = sub,
                    StartupType = startup,
                    IsFailed = isFailed
                });
            }
            return results;
        }
        catch
        {
            return [];
        }
    }

    public static List<ServiceItemDto> ParseSystemctlUnitsText(string output, Dictionary<string, string>? unitFileStates = null)
    {
        var results = new List<ServiceItemDto>();
        if (string.IsNullOrWhiteSpace(output)) return results;

        foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim().TrimStart('●', '*', ' ');
            var tokens = line.Split(' ', 5, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 4 || !tokens[0].EndsWith(".service", StringComparison.OrdinalIgnoreCase))
                continue;

            var unit = tokens[0];
            var active = tokens[2];
            var sub = tokens[3];
            var desc = tokens.Length >= 5 ? tokens[4].Trim() : string.Empty;
            var startup = unitFileStates is not null && unitFileStates.TryGetValue(unit, out var st) ? st : "";
            var isFailed = active.Equals("failed", StringComparison.OrdinalIgnoreCase) ||
                           sub.Equals("failed", StringComparison.OrdinalIgnoreCase);

            results.Add(new ServiceItemDto
            {
                Name = unit,
                DisplayName = unit,
                Description = desc,
                Status = active,
                SubState = sub,
                StartupType = startup,
                IsFailed = isFailed
            });
        }
        return results;
    }

    public static void ApplySystemctlShow(string output, IReadOnlyList<ServiceItemDto> services)
    {
        if (string.IsNullOrWhiteSpace(output) || services.Count == 0) return;

        var byName = services.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        var normalized = output.Replace("\r\n", "\n");
        foreach (var block in normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            string? id = null;
            int? pid = null;
            long? mem = null;
            int? exitCode = null;
            string? result = null;
            DateTime? startedAt = null;

            foreach (var rawLine in block.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = rawLine.IndexOf('=');
                if (eq <= 0) continue;
                var key = rawLine[..eq].Trim();
                var val = rawLine[(eq + 1)..].Trim();

                switch (key)
                {
                    case "Id":
                        id = val;
                        break;
                    case "MainPID":
                        if (int.TryParse(val, out var p) && p > 0) pid = p;
                        break;
                    case "MemoryCurrent":
                        if (long.TryParse(val, out var m) && m > 0 && m < long.MaxValue / 2) mem = m;
                        break;
                    case "ExecMainStatus":
                        if (int.TryParse(val, out var ec)) exitCode = ec;
                        break;
                    case "Result":
                        if (!string.IsNullOrWhiteSpace(val) && !val.Equals("success", StringComparison.OrdinalIgnoreCase))
                            result = val;
                        break;
                    case "ActiveEnterTimestamp":
                        if (!string.IsNullOrWhiteSpace(val) && DateTime.TryParse(val, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
                            startedAt = dt;
                        break;
                }
            }

            if (id is not null && byName.TryGetValue(id, out var svc))
            {
                svc.Pid = pid;
                svc.MemoryBytes = mem;
                svc.ExitCode = exitCode;
                svc.StartedAtUtc = startedAt;
                if (svc.IsFailed && !string.IsNullOrWhiteSpace(result))
                {
                    svc.FailureReason = exitCode.HasValue && exitCode.Value != 0
                        ? $"Result: {result} (exit code {exitCode.Value})"
                        : $"Result: {result}";
                }
            }
        }
    }

    public static List<ServiceLogLineDto> ParseJournalctlJsonLines(string output)
    {
        var lines = new List<ServiceLogLineDto>();
        if (string.IsNullOrWhiteSpace(output)) return lines;

        foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                using var doc = JsonDocument.Parse(rawLine);
                var root = doc.RootElement;
                var msg = GetString(root, "MESSAGE");
                if (string.IsNullOrWhiteSpace(msg)) continue;

                var ts = DateTime.UtcNow;
                var rtStr = GetString(root, "__REALTIME_TIMESTAMP");
                if (long.TryParse(rtStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var usec) && usec > 0)
                {
                    ts = DateTimeOffset.FromUnixTimeMilliseconds(usec / 1000).UtcDateTime;
                }

                var prio = GetString(root, "PRIORITY");
                var level = prio switch
                {
                    "0" or "1" or "2" => "Critical",
                    "3" => "Error",
                    "4" => "Warning",
                    _ => "Information"
                };

                lines.Add(new ServiceLogLineDto
                {
                    TimestampUtc = ts,
                    Level = level,
                    EventId = 0,
                    Message = msg.Length > 1024 ? msg[..1024] : msg
                });
            }
            catch { }
        }

        return lines;
    }

    public static async Task<string> RunPowerShellEncodedAsync(
        string script,
        int timeoutMs = 30_000,
        ILogger? logger = null,
        CancellationToken ct = default)
    {
        try
        {
            var fullScript = "$ProgressPreference = 'SilentlyContinue'; [Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " + script;
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(fullScript));
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {encoded}")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                logger?.LogWarning("Failed to start powershell.exe for read-only service collection.");
                return string.Empty;
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);

            var outTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var errTask = proc.StandardError.ReadToEndAsync(cts.Token);
            await Task.WhenAll(outTask, errTask);
            await proc.WaitForExitAsync(cts.Token);

            var stdout = outTask.Result;
            var stderr = errTask.Result;
            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                var errPreview = string.IsNullOrWhiteSpace(stderr) ? "<none>" : (stderr.Length > 400 ? stderr[..400] : stderr);
                logger?.LogWarning("PowerShell exited with code {ExitCode} (stdoutLen={OutLen}, stderr={Err})",
                    proc.ExitCode, stdout.Length, errPreview);
            }

            return stdout;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "PowerShell execution failed or timed out after {TimeoutMs}ms.", timeoutMs);
            return string.Empty;
        }
    }

    public static ServicesSnapshotDto ParseWindowsServicesAndTasksJson(string json, DateTime collectedAtUtc, ILogger? logger = null)
    {
        var snapshot = new ServicesSnapshotDto
        {
            OsType = OsPlatformType.Windows,
            CollectedAtUtc = collectedAtUtc
        };

        if (string.IsNullOrWhiteSpace(json)) return snapshot;

        var trimmed = json.Trim().TrimStart('\uFEFF');
        var firstBrace = trimmed.IndexOf('{');
        var lastBrace = trimmed.LastIndexOf('}');
        if (firstBrace >= 0 && lastBrace > firstBrace)
        {
            trimmed = trimmed[firstBrace..(lastBrace + 1)];
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;

            if (root.TryGetProperty("TaskHistoryEnabled", out var thElem) && thElem.ValueKind is JsonValueKind.True or JsonValueKind.False)
                snapshot.TaskHistoryEnabled = thElem.GetBoolean();

            var scmEvents = ParseEventArray(root, "ScmEvents");

            if (root.TryGetProperty("Services", out var svcsElem))
            {
                var items = AsArray(svcsElem);
                foreach (var item in items)
                {
                    var name = GetString(item, "Name");
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var displayName = GetString(item, "DisplayName");
                    var state = GetString(item, "State");
                    var startMode = GetString(item, "StartMode");
                    var exitCode = GetInt(item, "ExitCode");
                    var pid = GetInt(item, "ProcessId");

                    var svc = new ServiceItemDto
                    {
                        Name = name,
                        DisplayName = string.IsNullOrWhiteSpace(displayName) ? name : displayName,
                        Description = GetString(item, "Description"),
                        Status = state,
                        StartupType = startMode,
                        Account = GetString(item, "StartName"),
                        Pid = pid is > 0 ? pid : null,
                        ExitCode = exitCode
                    };

                    // Correlate SCM crash/stop events by DisplayName or ServiceName
                    var matchedEvents = scmEvents
                        .Where(e =>
                            (!string.IsNullOrWhiteSpace(svc.DisplayName) && e.Message.Contains(svc.DisplayName, StringComparison.OrdinalIgnoreCase)) ||
                            e.Message.Contains(svc.Name, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(e => e.TimestampUtc)
                        .Take(10)
                        .ToList();

                    if (matchedEvents.Count > 0)
                    {
                        svc.RecentLogs = matchedEvents;
                    }

                    var isStopped = state.Equals("Stopped", StringComparison.OrdinalIgnoreCase);
                    var isAuto = startMode.StartsWith("Auto", StringComparison.OrdinalIgnoreCase);
                    var hasNonZeroExit = exitCode.HasValue && exitCode.Value != 0;

                    if (isStopped && (hasNonZeroExit || (isAuto && matchedEvents.Count > 0)))
                    {
                        svc.IsFailed = true;
                        svc.FailureReason = matchedEvents.Count > 0
                            ? Shorten(matchedEvents[0].Message, 320)
                            : $"Stopped unexpectedly with Win32 exit code {exitCode}";
                    }
                    else if (isStopped && matchedEvents.Count > 0)
                    {
                        svc.FailureReason = Shorten(matchedEvents[0].Message, 320);
                    }
                    else if (isStopped && isAuto)
                    {
                        svc.FailureReason = "Automatic service is currently stopped.";
                    }

                    snapshot.Services.Add(svc);
                }
            }

            var taskEvents = ParseTaskEventArray(root, "TaskEvents");
            if (root.TryGetProperty("Tasks", out var tasksElem))
            {
                foreach (var item in AsArray(tasksElem))
                {
                    var name = GetString(item, "TaskName");
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var path = GetString(item, "TaskPath");
                    var fullTaskPath = $"{path}{name}";
                    var lastResult = GetLong(item, "LastTaskResult");

                    var history = taskEvents
                        .Where(e =>
                            (!string.IsNullOrWhiteSpace(e.TaskName) &&
                             (e.TaskName.Equals(fullTaskPath, StringComparison.OrdinalIgnoreCase) ||
                              e.TaskName.Equals(name, StringComparison.OrdinalIgnoreCase))) ||
                            e.Message.Contains(fullTaskPath, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(e => e.TimestampUtc)
                        .Take(10)
                        .Select(e => new ScheduledTaskRunDto
                        {
                            TimestampUtc = e.TimestampUtc,
                            EventId = e.EventId,
                            Outcome = e.Outcome,
                            ResultCode = e.ResultCode,
                            Message = Shorten(e.Message, 280)
                        })
                        .ToList();

                    snapshot.ScheduledTasks.Add(new ScheduledTaskDto
                    {
                        Name = name,
                        Path = string.IsNullOrWhiteSpace(path) ? "\\" : path,
                        State = GetString(item, "State"),
                        Description = Shorten(GetString(item, "Description"), 300),
                        Author = GetString(item, "Author"),
                        LastRunTimeUtc = GetDateTimeUtc(item, "LastRunTime"),
                        NextRunTimeUtc = GetDateTimeUtc(item, "NextRunTime"),
                        LastTaskResult = lastResult,
                        LastTaskResultText = DescribeTaskResult(lastResult),
                        NumberOfMissedRuns = GetInt(item, "NumberOfMissedRuns") ?? 0,
                        ActionsSummary = Shorten(GetString(item, "ActionsSummary"), 250),
                        RunHistory = history
                    });
                }
            }
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed parsing Windows services/tasks JSON (len={Len})", json.Length);
        }

        return snapshot;
    }

    public static List<ServiceLogLineDto> ParseWindowsServiceLogJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            var list = new List<ServiceLogLineDto>();
            foreach (var item in AsArray(doc.RootElement))
            {
                var msg = GetString(item, "Message");
                if (string.IsNullOrWhiteSpace(msg)) continue;
                list.Add(new ServiceLogLineDto
                {
                    TimestampUtc = GetDateTimeUtc(item, "TimeCreated") ?? DateTime.UtcNow,
                    Level = NormalizeWindowsLevel(GetString(item, "LevelDisplayName")),
                    EventId = GetInt(item, "Id") ?? 0,
                    Message = Shorten(msg, 1024)
                });
            }
            return list;
        }
        catch
        {
            return [];
        }
    }

    private static List<ServiceLogLineDto> ParseEventArray(JsonElement root, string prop)
    {
        var list = new List<ServiceLogLineDto>();
        if (!root.TryGetProperty(prop, out var elem)) return list;
        foreach (var item in AsArray(elem))
        {
            var msg = GetString(item, "Message");
            if (string.IsNullOrWhiteSpace(msg)) continue;
            list.Add(new ServiceLogLineDto
            {
                TimestampUtc = GetDateTimeUtc(item, "TimeCreated") ?? DateTime.UtcNow,
                Level = NormalizeWindowsLevel(GetString(item, "LevelDisplayName")),
                EventId = GetInt(item, "Id") ?? 0,
                Message = Shorten(msg, 1024)
            });
        }
        return list;
    }

    private static List<(DateTime TimestampUtc, int EventId, string TaskName, string Outcome, string ResultCode, string Message)> ParseTaskEventArray(JsonElement root, string prop)
    {
        var list = new List<(DateTime, int, string, string, string, string)>();
        if (!root.TryGetProperty(prop, out var elem)) return list;
        foreach (var item in AsArray(elem))
        {
            var id = GetInt(item, "Id") ?? 0;
            var msg = GetString(item, "Message");
            var taskName = GetString(item, "TaskName");
            var resultCode = GetString(item, "ResultCode");
            var outcome = id switch
            {
                100 => "Started",
                102 => "Completed",
                103 => "Failed to Start",
                111 => "Terminated",
                200 => "Action Started",
                201 => "Action Completed",
                _ => $"Event {id}"
            };
            list.Add((GetDateTimeUtc(item, "TimeCreated") ?? DateTime.UtcNow, id, taskName, outcome, resultCode, msg));
        }
        return list;
    }

    private static List<JsonElement> AsArray(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Array => el.EnumerateArray().ToList(),
        JsonValueKind.Object => [el],
        _ => []
    };

    private static string NormalizeWindowsLevel(string? raw) => (raw ?? string.Empty).ToLowerInvariant() switch
    {
        "critical" => "Critical",
        "error" => "Error",
        "warning" => "Warning",
        _ => "Information"
    };

    private static string Shorten(string? val, int max)
    {
        if (string.IsNullOrWhiteSpace(val)) return string.Empty;
        var clean = val.Replace("\r\n", " ").Replace('\n', ' ').Trim();
        return clean.Length <= max ? clean : clean[..max];
    }

    private static string GetString(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return string.Empty;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? string.Empty,
            JsonValueKind.Number => v.GetRawText(),
            _ => string.Empty
        };
    }

    private static int? GetInt(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var isv)) return isv;
        return null;
    }

    private static long? GetLong(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l)) return l;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ls)) return ls;
        return null;
    }

    private static DateTime? GetDateTimeUtc(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v) || v.ValueKind != JsonValueKind.String) return null;
        var s = v.GetString();
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt))
        {
            // Ignore sentinel 1999-11-30 returned by Task Scheduler for "never run"
            if (dt.Year < 2000) return null;
            return dt;
        }
        return null;
    }
}

/// <summary>
/// Strictly read-only Linux systemd units & journald per-service log collector (Cockpit-style).
/// </summary>
public sealed class LinuxSystemdServiceCollector(ILogger<LinuxSystemdServiceCollector> logger) : IServiceCollector
{
    public async Task<ServicesSnapshotDto> CollectAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = new ServicesSnapshotDto
        {
            OsType = OsPlatformType.Linux,
            CollectedAtUtc = DateTime.UtcNow
        };

        var unitFilesOut = await SystemInfoParsers.RunReadOnlyCommandAsync(
            "systemctl", "list-unit-files --type=service --no-pager --no-legend", 10_000, cancellationToken);
        var unitFileStates = ServiceParsers.ParseSystemctlUnitFiles(unitFilesOut);

        var jsonOut = await SystemInfoParsers.RunReadOnlyCommandAsync(
            "systemctl", "list-units --type=service --all --no-pager --no-legend --output=json", 10_000, cancellationToken);
        var services = ServiceParsers.ParseSystemctlUnitsJson(jsonOut, unitFileStates);

        if (services.Count == 0)
        {
            var textOut = await SystemInfoParsers.RunReadOnlyCommandAsync(
                "systemctl", "list-units --type=service --all --no-pager --no-legend", 10_000, cancellationToken);
            services = ServiceParsers.ParseSystemctlUnitsText(textOut, unitFileStates);
        }

        // Batch-fetch PID, memory, exit code, and result for active/failed units (read-only)
        var interesting = services
            .Where(s => (s.IsFailed || s.Status.Equals("active", StringComparison.OrdinalIgnoreCase)) && ServiceParsers.IsValidUnitOrServiceName(s.Name))
            .Take(150)
            .ToList();

        if (interesting.Count > 0)
        {
            var args = $"show {string.Join(' ', interesting.Select(s => s.Name))} --property=Id,MainPID,MemoryCurrent,Result,ExecMainStatus,ActiveEnterTimestamp";
            var showOut = await SystemInfoParsers.RunReadOnlyCommandAsync("systemctl", args, 15_000, cancellationToken);
            ServiceParsers.ApplySystemctlShow(showOut, services);
        }

        // Automatically attach recent journald error lines for failed units (up to 10)
        foreach (var failed in services.Where(s => s.IsFailed && ServiceParsers.IsValidUnitOrServiceName(s.Name)).Take(10))
        {
            try
            {
                var logOut = await SystemInfoParsers.RunReadOnlyCommandAsync(
                    "journalctl", $"-u {failed.Name} -n 15 --no-pager -o json", 8_000, cancellationToken);
                failed.RecentLogs = ServiceParsers.ParseJournalctlJsonLines(logOut);
                if (string.IsNullOrWhiteSpace(failed.FailureReason) && failed.RecentLogs.Count > 0)
                {
                    failed.FailureReason = failed.RecentLogs[^1].Message;
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Unable to fetch journald logs for failed unit {Unit}", failed.Name);
            }
        }

        snapshot.Services = services
            .OrderByDescending(s => s.IsFailed)
            .ThenByDescending(s => s.Status.Equals("active", StringComparison.OrdinalIgnoreCase))
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return snapshot;
    }

    public async Task<ServiceLogResultDto> FetchServiceLogsAsync(ServiceLogCommandDto command, CancellationToken cancellationToken = default)
    {
        var result = new ServiceLogResultDto
        {
            RequestId = command.RequestId,
            ServiceName = command.ServiceName,
            CompletedAtUtc = DateTime.UtcNow
        };

        if (!ServiceParsers.IsValidUnitOrServiceName(command.ServiceName))
        {
            result.Status = "Failed";
            result.ErrorMessage = "Invalid systemd unit name.";
            return result;
        }

        var maxLines = Math.Clamp(command.MaxLines, 10, 500);
        var output = await SystemInfoParsers.RunReadOnlyCommandAsync(
            "journalctl", $"-u {command.ServiceName} -n {maxLines} --no-pager -o json", 15_000, cancellationToken);

        result.Lines = ServiceParsers.ParseJournalctlJsonLines(output);
        result.Status = "Completed";
        result.CompletedAtUtc = DateTime.UtcNow;
        return result;
    }
}

/// <summary>
/// Strictly read-only Windows Services, SCM failure reason, and Scheduled Tasks + Run History collector.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsServiceCollector(ILogger<WindowsServiceCollector> logger) : IServiceCollector
{
    public async Task<ServicesSnapshotDto> CollectAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        const string script = """
            $svcs = @(Get-CimInstance Win32_Service -ErrorAction SilentlyContinue | Select-Object Name,DisplayName,State,StartMode,StartName,ProcessId,Description,ExitCode)
            $scm = @()
            try {
                $scm = @(Get-WinEvent -FilterHashtable @{ LogName='System'; ProviderName='Service Control Manager'; Id=@(7000,7001,7023,7024,7031,7034) } -MaxEvents 150 -ErrorAction SilentlyContinue | ForEach-Object {
                    [pscustomobject]@{
                        TimeCreated = $_.TimeCreated.ToUniversalTime().ToString('o')
                        Id = $_.Id
                        LevelDisplayName = $_.LevelDisplayName
                        Message = $_.Message
                    }
                })
            } catch {}
            $tasks = @()
            try {
                $tasks = @(Get-ScheduledTask -ErrorAction SilentlyContinue | ForEach-Object {
                    $i = $null
                    try { $i = $_ | Get-ScheduledTaskInfo -ErrorAction SilentlyContinue } catch {}
                    $act = ($_.Actions | ForEach-Object { $_.Execute }) -join ', '
                    [pscustomobject]@{
                        TaskName = $_.TaskName
                        TaskPath = $_.TaskPath
                        State = [string]$_.State
                        Author = [string]$_.Author
                        Description = [string]$_.Description
                        LastRunTime = if ($i -and $i.LastRunTime) { $i.LastRunTime.ToUniversalTime().ToString('o') } else { $null }
                        NextRunTime = if ($i -and $i.NextRunTime) { $i.NextRunTime.ToUniversalTime().ToString('o') } else { $null }
                        LastTaskResult = if ($i) { $i.LastTaskResult } else { $null }
                        NumberOfMissedRuns = if ($i) { $i.NumberOfMissedRuns } else { 0 }
                        ActionsSummary = $act
                    }
                })
            } catch {}
            $histEnabled = $false
            $tev = @()
            try {
                $li = Get-WinEvent -ListLog 'Microsoft-Windows-TaskScheduler/Operational' -ErrorAction SilentlyContinue
                if ($li -and $li.IsEnabled) {
                    $histEnabled = $true
                    $tev = @(Get-WinEvent -FilterHashtable @{ LogName='Microsoft-Windows-TaskScheduler/Operational'; Id=@(100,102,103,111,200,201) } -MaxEvents 300 -ErrorAction SilentlyContinue | ForEach-Object {
                        $tn = if ($_.Properties.Count -gt 0) { [string]$_.Properties[0].Value } else { '' }
                        $rc = if ($_.Properties.Count -gt 2) { [string]$_.Properties[2].Value } else { '' }
                        [pscustomobject]@{
                            TimeCreated = $_.TimeCreated.ToUniversalTime().ToString('o')
                            Id = $_.Id
                            TaskName = $tn
                            ResultCode = $rc
                            Message = $_.Message
                        }
                    })
                }
            } catch {}
            [pscustomobject]@{ Services = $svcs; ScmEvents = $scm; Tasks = $tasks; TaskEvents = $tev; TaskHistoryEnabled = $histEnabled } | ConvertTo-Json -Depth 4 -Compress
            """;

        var json = await ServiceParsers.RunPowerShellEncodedAsync(script, 30_000, logger, cancellationToken);
        var snapshot = ServiceParsers.ParseWindowsServicesAndTasksJson(json, now, logger);

        snapshot.Services = snapshot.Services
            .OrderByDescending(s => s.IsFailed)
            .ThenByDescending(s => s.Status.Equals("Running", StringComparison.OrdinalIgnoreCase))
            .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        snapshot.ScheduledTasks = snapshot.ScheduledTasks
            .OrderByDescending(t => t.State.Equals("Running", StringComparison.OrdinalIgnoreCase))
            .ThenBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        logger.LogInformation("Collected Windows services snapshot: {Services} services, {Tasks} scheduled tasks (TaskHistoryEnabled={History})",
            snapshot.Services.Count, snapshot.ScheduledTasks.Count, snapshot.TaskHistoryEnabled);

        return snapshot;
    }

    public async Task<ServiceLogResultDto> FetchServiceLogsAsync(ServiceLogCommandDto command, CancellationToken cancellationToken = default)
    {
        var result = new ServiceLogResultDto
        {
            RequestId = command.RequestId,
            ServiceName = command.ServiceName,
            CompletedAtUtc = DateTime.UtcNow
        };

        if (!ServiceParsers.IsValidUnitOrServiceName(command.ServiceName))
        {
            result.Status = "Failed";
            result.ErrorMessage = "Invalid Windows service name.";
            return result;
        }

        try
        {
            var maxLines = Math.Clamp(command.MaxLines, 10, 500);
            var safeName = command.ServiceName.Replace("'", "''");
            var script = $$"""
                $term = '{{safeName}}'
                $disp = try { (Get-Service -Name $term -ErrorAction SilentlyContinue).DisplayName } catch { '' }
                $ev = @(Get-WinEvent -FilterHashtable @{ LogName=@('System','Application') } -MaxEvents 600 -ErrorAction SilentlyContinue |
                    Where-Object { ($_.Message -and ($_.Message -like ('*' + $term + '*') -or ($disp -and $_.Message -like ('*' + $disp + '*')))) -or ($_.ProviderName -like ('*' + $term + '*')) } |
                    Select-Object -First {{maxLines}} | ForEach-Object {
                        [pscustomobject]@{
                            TimeCreated = $_.TimeCreated.ToUniversalTime().ToString('o')
                            Id = $_.Id
                            LevelDisplayName = $_.LevelDisplayName
                            Message = $_.Message
                        }
                    })
                $ev | ConvertTo-Json -Compress
                """;

            var json = await ServiceParsers.RunPowerShellEncodedAsync(script, 20_000, logger, cancellationToken);
            result.Lines = ServiceParsers.ParseWindowsServiceLogJson(json);
            result.Status = "Completed";
            result.CompletedAtUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            result.Status = "Failed";
            result.ErrorMessage = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
            logger.LogDebug(ex, "Failed fetching Windows logs for service {ServiceName}", command.ServiceName);
        }

        return result;
    }
}
