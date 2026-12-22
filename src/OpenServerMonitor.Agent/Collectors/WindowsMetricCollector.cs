using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Agent.Collectors;

[SupportedOSPlatform("windows")]
public sealed class WindowsMetricCollector : IMetricCollector
{
    private (ulong Idle, ulong Kernel, ulong User)? _prevCpuTimes;
    private readonly Dictionary<string, (PerformanceCounter ReadBytes, PerformanceCounter WriteBytes, PerformanceCounter ReadOps, PerformanceCounter WriteOps)> _diskCounters = new(StringComparer.OrdinalIgnoreCase);

    public Task<MetricBatchDto> CollectAsync(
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
            OsType = OsPlatformType.Windows,
            OsVersion = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            AgentVersion = typeof(WindowsMetricCollector).Assembly.GetName().Version?.ToString() ?? "1.0.0",
            AwsInstanceId = awsMetadata?.InstanceId,
            AwsRegion = awsMetadata?.Region,
            AwsInstanceType = awsMetadata?.InstanceType,
            Cpu = CollectCpu(),
            Memory = CollectMemory(),
            Disks = CollectDisksWithIo(excludedDisks),
            Processes = SharedCollectorHelpers.CollectProcesses(),
            Sessions = CollectWindowsSessions(),
            NetworkInterfaces = SharedCollectorHelpers.CollectNetworkInterfaces()
        };

        return Task.FromResult(batch);
    }

    private List<DiskMetricDto> CollectDisksWithIo(IReadOnlyCollection<string> excludedDisks)
    {
        var drives = SharedCollectorHelpers.CollectDrives(excludedDisks);
        foreach (var d in drives)
        {
            try
            {
                var instance = d.MountPoint.TrimEnd('\\');
                if (string.IsNullOrWhiteSpace(instance)) continue;

                if (!_diskCounters.TryGetValue(instance, out var c))
                {
                    c = (
                        new PerformanceCounter("LogicalDisk", "Disk Read Bytes/sec", instance, readOnly: true),
                        new PerformanceCounter("LogicalDisk", "Disk Write Bytes/sec", instance, readOnly: true),
                        new PerformanceCounter("LogicalDisk", "Disk Reads/sec", instance, readOnly: true),
                        new PerformanceCounter("LogicalDisk", "Disk Writes/sec", instance, readOnly: true));
                    _diskCounters[instance] = c;
                    // Prime counters once; first reading is 0.
                    _ = c.ReadBytes.NextValue();
                    _ = c.WriteBytes.NextValue();
                    _ = c.ReadOps.NextValue();
                    _ = c.WriteOps.NextValue();
                }
                else
                {
                    d.ReadBytesPerSec = Math.Round(c.ReadBytes.NextValue(), 2);
                    d.WriteBytesPerSec = Math.Round(c.WriteBytes.NextValue(), 2);
                    d.ReadIops = Math.Round(c.ReadOps.NextValue(), 2);
                    d.WriteIops = Math.Round(c.WriteOps.NextValue(), 2);
                }
            }
            catch
            {
                // Ignore drives without LogicalDisk performance counter instances (e.g., network shares).
            }
        }
        return drives;
    }

    private CpuMetricDto CollectCpu()
    {
        var dto = new CpuMetricDto { CoreCount = Environment.ProcessorCount };
        if (GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            var idle = ToUInt64(idleFt);
            var kernel = ToUInt64(kernelFt);
            var user = ToUInt64(userFt);

            if (_prevCpuTimes is { } prev)
            {
                var dIdle = idle - prev.Idle;
                var dKernel = kernel - prev.Kernel; // includes idle on Windows
                var dUser = user - prev.User;
                var total = dKernel + dUser;
                if (total > 0)
                {
                    var sysOnly = dKernel >= dIdle ? dKernel - dIdle : 0;
                    dto.UserPercent = Math.Round((double)dUser / total * 100.0, 2);
                    dto.SystemPercent = Math.Round((double)sysOnly / total * 100.0, 2);
                    dto.IdlePercent = Math.Round((double)dIdle / total * 100.0, 2);
                    dto.TotalPercent = Math.Clamp(Math.Round(100.0 - dto.IdlePercent, 2), 0, 100);
                }
            }

            _prevCpuTimes = (idle, kernel, user);
        }

        // Fill per-core placeholder matching core count when per-core PDH isn't polled.
        dto.PerCorePercent = Enumerable.Repeat(dto.TotalPercent, dto.CoreCount).ToArray();
        return dto;
    }

    private static MemoryMetricDto CollectMemory()
    {
        var dto = new MemoryMetricDto();
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref status))
        {
            var total = (long)status.ullTotalPhys;
            var avail = (long)status.ullAvailPhys;
            var used = Math.Max(0, total - avail);
            var pageTotal = (long)status.ullTotalPageFile;
            var pageAvail = (long)status.ullAvailPageFile;
            var pageUsed = Math.Max(0, pageTotal - pageAvail);

            dto.TotalBytes = total;
            dto.AvailableBytes = avail;
            dto.UsedBytes = used;
            dto.UsedPercent = total > 0 ? Math.Round((double)used / total * 100.0, 2) : 0;
            dto.SwapTotalBytes = Math.Max(0, pageTotal - total);
            dto.SwapUsedBytes = Math.Max(0, pageUsed - used);
            dto.SwapUsedPercent = dto.SwapTotalBytes > 0
                ? Math.Round((double)dto.SwapUsedBytes / dto.SwapTotalBytes * 100.0, 2)
                : 0;
        }
        return dto;
    }

    private static List<SessionMetricDto> CollectWindowsSessions()
    {
        var results = new List<SessionMetricDto>();
        var pSessionInfo = IntPtr.Zero;
        try
        {
            if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out pSessionInfo, out var count))
                return results;

            var dataSize = Marshal.SizeOf<WTS_SESSION_INFO>();
            for (var i = 0; i < count; i++)
            {
                var current = pSessionInfo + (i * dataSize);
                var si = Marshal.PtrToStructure<WTS_SESSION_INFO>(current);
                var user = QuerySessionString(si.SessionID, WTS_INFO_CLASS.WTSUserName);
                if (string.IsNullOrWhiteSpace(user))
                    continue;

                var winStation = si.pWinStationName ?? "";
                results.Add(new SessionMetricDto
                {
                    SessionId = si.SessionID.ToString(),
                    Username = user,
                    SessionType = winStation.StartsWith("RDP", StringComparison.OrdinalIgnoreCase) ? "RDP" : "Interactive",
                    ClientHost = QuerySessionString(si.SessionID, WTS_INFO_CLASS.WTSClientName),
                    State = si.State.ToString()
                });
            }
        }
        catch
        {
            // Ignore when running without WTS access.
        }
        finally
        {
            if (pSessionInfo != IntPtr.Zero)
                WTSFreeMemory(pSessionInfo);
        }
        return results;
    }

    private static string QuerySessionString(uint sessionId, WTS_INFO_CLASS infoClass)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, sessionId, infoClass, out var buffer, out _))
            return string.Empty;
        try
        {
            return Marshal.PtrToStringAnsi(buffer) ?? string.Empty;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
                WTSFreeMemory(buffer);
        }
    }

    private static ulong ToUInt64(FILETIME ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    private enum WTS_CONNECTSTATE_CLASS
    {
        WTSActive, WTSConnected, WTSConnectQuery, WTSShadow, WTSDisconnected,
        WTSIdle, WTSListen, WTSReset, WTSDown, WTSInit
    }

    private enum WTS_INFO_CLASS
    {
        WTSUserName = 5,
        WTSClientName = 10
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WTS_SESSION_INFO
    {
        public uint SessionID;
        [MarshalAs(UnmanagedType.LPStr)] public string? pWinStationName;
        public WTS_CONNECTSTATE_CLASS State;
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSEnumerateSessions(IntPtr hServer, int reserved, int version, out IntPtr ppSessionInfo, out int pCount);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQuerySessionInformation(IntPtr hServer, uint sessionId, WTS_INFO_CLASS wtsInfoClass, out IntPtr ppBuffer, out uint pBytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr pMemory);
}
