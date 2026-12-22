using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Agent.Collectors;

public sealed class LinuxMetricCollector : IMetricCollector
{
    private (long User, long Nice, long System, long Idle, long IoWait, long Irq, long SoftIrq)? _prevTotal;
    private Dictionary<int, (long User, long Nice, long System, long Idle, long IoWait, long Irq, long SoftIrq)> _prevCores = new();
    private readonly Dictionary<string, (long Reads, long ReadBytes, long Writes, long WriteBytes, DateTime AtUtc)> _prevDiskStats = new(StringComparer.Ordinal);

    public async Task<MetricBatchDto> CollectAsync(
        Guid agentId,
        IReadOnlyCollection<string> excludedDisks,
        AwsEc2Metadata? awsMetadata,
        CancellationToken cancellationToken = default)
    {
        var batch = new MetricBatchDto
        {
            BatchId = Guid.NewGuid(),
            AgentId = agentId,
            RecordedAtUtc = DateTime.UtcNow,
            Hostname = Environment.MachineName,
            OsType = OsPlatformType.Linux,
            OsVersion = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            AgentVersion = typeof(LinuxMetricCollector).Assembly.GetName().Version?.ToString() ?? "1.0.0",
            AwsInstanceId = awsMetadata?.InstanceId,
            AwsRegion = awsMetadata?.Region,
            AwsInstanceType = awsMetadata?.InstanceType,
            Cpu = await CollectCpuAsync(cancellationToken),
            Memory = await CollectMemoryAsync(cancellationToken),
            Disks = await CollectDisksWithIoAsync(excludedDisks, cancellationToken),
            Processes = SharedCollectorHelpers.CollectProcesses(ReadLinuxPrivateBytes),
            Sessions = await CollectSessionsAsync(cancellationToken),
            NetworkInterfaces = SharedCollectorHelpers.CollectNetworkInterfaces()
        };

        return batch;
    }

    private async Task<List<DiskMetricDto>> CollectDisksWithIoAsync(IReadOnlyCollection<string> excludedDisks, CancellationToken ct)
    {
        var drives = SharedCollectorHelpers.CollectDrives(excludedDisks);
        try
        {
            if (!File.Exists("/proc/mounts") || !File.Exists("/proc/diskstats"))
                return drives;

            var mountToDev = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in await File.ReadAllLinesAsync("/proc/mounts", ct))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[0].StartsWith("/dev/", StringComparison.Ordinal))
                {
                    mountToDev[parts[1]] = Path.GetFileName(parts[0]);
                }
            }

            var now = DateTime.UtcNow;
            var statsByDev = new Dictionary<string, (long Reads, long ReadBytes, long Writes, long WriteBytes)>(StringComparer.Ordinal);
            foreach (var line in await File.ReadAllLinesAsync("/proc/diskstats", ct))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 10) continue;
                var dev = parts[2];
                var reads = ParseLong(parts[3]);
                var readSectors = ParseLong(parts[5]);
                var writes = ParseLong(parts[7]);
                var writeSectors = ParseLong(parts[9]);
                statsByDev[dev] = (reads, readSectors * 512L, writes, writeSectors * 512L);
            }

            foreach (var d in drives)
            {
                if (!mountToDev.TryGetValue(d.MountPoint, out var dev) ||
                    !statsByDev.TryGetValue(dev, out var cur))
                    continue;

                if (_prevDiskStats.TryGetValue(dev, out var prev))
                {
                    var dt = (now - prev.AtUtc).TotalSeconds;
                    if (dt > 0.1)
                    {
                        d.ReadIops = Math.Max(0, Math.Round((cur.Reads - prev.Reads) / dt, 2));
                        d.WriteIops = Math.Max(0, Math.Round((cur.Writes - prev.Writes) / dt, 2));
                        d.ReadBytesPerSec = Math.Max(0, Math.Round((cur.ReadBytes - prev.ReadBytes) / dt, 2));
                        d.WriteBytesPerSec = Math.Max(0, Math.Round((cur.WriteBytes - prev.WriteBytes) / dt, 2));
                    }
                }
                _prevDiskStats[dev] = (cur.Reads, cur.ReadBytes, cur.Writes, cur.WriteBytes, now);
            }
        }
        catch
        {
            // Ignore read failures on restricted containers.
        }
        return drives;
    }

    private async Task<CpuMetricDto> CollectCpuAsync(CancellationToken ct)
    {
        var dto = new CpuMetricDto { CoreCount = Environment.ProcessorCount };
        try
        {
            var lines = await File.ReadAllLinesAsync("/proc/stat", ct);
            var perCore = new List<double>();
            var newCores = new Dictionary<int, (long, long, long, long, long, long, long)>();

            foreach (var line in lines)
            {
                if (!line.StartsWith("cpu", StringComparison.Ordinal))
                    break;

                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 8) continue;

                var cur = (
                    User: ParseLong(parts[1]),
                    Nice: ParseLong(parts[2]),
                    System: ParseLong(parts[3]),
                    Idle: ParseLong(parts[4]),
                    IoWait: ParseLong(parts[5]),
                    Irq: ParseLong(parts[6]),
                    SoftIrq: ParseLong(parts[7]));

                if (parts[0] == "cpu")
                {
                    if (_prevTotal is { } prev)
                    {
                        var dUser = cur.User + cur.Nice - (prev.User + prev.Nice);
                        var dSys = cur.System + cur.Irq + cur.SoftIrq - (prev.System + prev.Irq + prev.SoftIrq);
                        var dIo = cur.IoWait - prev.IoWait;
                        var dIdle = cur.Idle - prev.Idle;
                        var total = dUser + dSys + dIo + dIdle;
                        if (total > 0)
                        {
                            dto.UserPercent = Math.Round((double)dUser / total * 100.0, 2);
                            dto.SystemPercent = Math.Round((double)dSys / total * 100.0, 2);
                            dto.IoWaitPercent = Math.Round((double)dIo / total * 100.0, 2);
                            dto.IdlePercent = Math.Round((double)dIdle / total * 100.0, 2);
                            dto.TotalPercent = Math.Clamp(Math.Round(100.0 - dto.IdlePercent, 2), 0, 100);
                        }
                    }
                    _prevTotal = cur;
                }
                else if (int.TryParse(parts[0][3..], out var coreIdx))
                {
                    double corePct = 0;
                    if (_prevCores.TryGetValue(coreIdx, out var pCore))
                    {
                        var dIdle = cur.Idle - pCore.Item4;
                        var dTotal = (cur.User + cur.Nice + cur.System + cur.Idle + cur.IoWait + cur.Irq + cur.SoftIrq)
                                   - (pCore.Item1 + pCore.Item2 + pCore.Item3 + pCore.Item4 + pCore.Item5 + pCore.Item6 + pCore.Item7);
                        if (dTotal > 0)
                            corePct = Math.Clamp(Math.Round((1.0 - (double)dIdle / dTotal) * 100.0, 2), 0, 100);
                    }
                    perCore.Add(corePct);
                    newCores[coreIdx] = cur;
                }
            }

            _prevCores = newCores;
            dto.PerCorePercent = [.. perCore];
            if (perCore.Count > 0) dto.CoreCount = perCore.Count;

            if (File.Exists("/proc/loadavg"))
            {
                var loadText = await File.ReadAllTextAsync("/proc/loadavg", ct);
                var parts = loadText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3)
                {
                    dto.LoadAverage1m = ParseDouble(parts[0]);
                    dto.LoadAverage5m = ParseDouble(parts[1]);
                    dto.LoadAverage15m = ParseDouble(parts[2]);
                }
            }
        }
        catch
        {
            // Ignore read failures on restricted containers.
        }
        return dto;
    }

    private static async Task<MemoryMetricDto> CollectMemoryAsync(CancellationToken ct)
    {
        var dto = new MemoryMetricDto();
        try
        {
            var values = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var line in await File.ReadAllLinesAsync("/proc/meminfo", ct))
            {
                var idx = line.IndexOf(':');
                if (idx <= 0) continue;
                var key = line[..idx];
                var rest = line[(idx + 1)..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (rest.Length >= 1 && long.TryParse(rest[0], out var kb))
                {
                    values[key] = kb * 1024L;
                }
            }

            var total = values.GetValueOrDefault("MemTotal");
            var avail = values.GetValueOrDefault("MemAvailable", values.GetValueOrDefault("MemFree"));
            var cached = values.GetValueOrDefault("Cached");
            var buffers = values.GetValueOrDefault("Buffers");
            var used = Math.Max(0, total - avail);
            var swapTotal = values.GetValueOrDefault("SwapTotal");
            var swapFree = values.GetValueOrDefault("SwapFree");
            var swapUsed = Math.Max(0, swapTotal - swapFree);

            dto.TotalBytes = total;
            dto.AvailableBytes = avail;
            dto.UsedBytes = used;
            dto.CachedBytes = cached;
            dto.BuffersBytes = buffers;
            dto.UsedPercent = total > 0 ? Math.Round((double)used / total * 100.0, 2) : 0;
            dto.SwapTotalBytes = swapTotal;
            dto.SwapUsedBytes = swapUsed;
            dto.SwapUsedPercent = swapTotal > 0 ? Math.Round((double)swapUsed / swapTotal * 100.0, 2) : 0;
        }
        catch
        {
            // Ignore read failures.
        }
        return dto;
    }

    private static long ReadLinuxPrivateBytes(int pid)
    {
        try
        {
            var rollup = $"/proc/{pid}/smaps_rollup";
            if (File.Exists(rollup))
            {
                long privateClean = 0, privateDirty = 0;
                foreach (var line in File.ReadLines(rollup))
                {
                    if (line.StartsWith("Private_Clean:", StringComparison.Ordinal))
                        privateClean = ParseKbLine(line);
                    else if (line.StartsWith("Private_Dirty:", StringComparison.Ordinal))
                        privateDirty = ParseKbLine(line);
                }
                if (privateClean + privateDirty > 0)
                    return privateClean + privateDirty;
            }
        }
        catch
        {
            // Permission denied for other users' smaps_rollup when unprivileged.
        }
        return 0;
    }

    private static async Task<List<SessionMetricDto>> CollectSessionsAsync(CancellationToken ct)
    {
        var sessions = await TryRunLoginctlAsync(ct);
        if (sessions.Count > 0) return sessions;
        return await TryRunWhoAsync(ct);
    }

    private static async Task<List<SessionMetricDto>> TryRunLoginctlAsync(CancellationToken ct)
    {
        var list = new List<SessionMetricDto>();
        try
        {
            var psi = new ProcessStartInfo("loginctl", "list-sessions --output=json")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            using var proc = Process.Start(psi);
            if (proc is null) return list;
            var output = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(output)) return list;

            using var doc = JsonDocument.Parse(output);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                list.Add(new SessionMetricDto
                {
                    SessionId = item.TryGetProperty("session", out var s) ? s.GetString() ?? "" : "",
                    Username = item.TryGetProperty("user", out var u) ? u.GetString() ?? "" : "",
                    SessionType = item.TryGetProperty("tty", out var t) && !string.IsNullOrWhiteSpace(t.GetString()) ? "SSH/TTY" : "GUI/Session",
                    ClientHost = item.TryGetProperty("seat", out var seat) ? seat.GetString() ?? "" : "",
                    State = "Active"
                });
            }
        }
        catch
        {
            // loginctl unavailable in containers.
        }
        return list;
    }

    private static async Task<List<SessionMetricDto>> TryRunWhoAsync(CancellationToken ct)
    {
        var list = new List<SessionMetricDto>();
        try
        {
            var psi = new ProcessStartInfo("who")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            using var proc = Process.Start(psi);
            if (proc is null) return list;
            var output = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            if (proc.ExitCode != 0) return list;

            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                var host = parts.FirstOrDefault(p => p.StartsWith('(') && p.EndsWith(')'))?.Trim('(', ')') ?? "";
                list.Add(new SessionMetricDto
                {
                    SessionId = parts[1],
                    Username = parts[0],
                    SessionType = parts[1].StartsWith("pts/", StringComparison.Ordinal) ? "SSH" : "Console/X11",
                    ClientHost = host,
                    State = "Active"
                });
            }
        }
        catch
        {
            // Ignore.
        }
        return list;
    }

    private static long ParseKbLine(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && long.TryParse(parts[1], out var kb) ? kb * 1024L : 0;
    }

    private static long ParseLong(string s) => long.TryParse(s, out var v) ? v : 0;
    private static double ParseDouble(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
}
