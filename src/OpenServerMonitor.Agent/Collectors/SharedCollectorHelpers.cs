using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using OpenServerMonitor.Shared;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Agent.Collectors;

internal static class SharedCollectorHelpers
{
    private static readonly Dictionary<string, (long RxBytes, long TxBytes, long RxPkts, long TxPkts, DateTime AtUtc)> PrevNet = new();
    private static readonly Dictionary<int, (TimeSpan CpuTime, DateTime AtUtc)> PrevProcCpu = new();
    private static readonly object Sync = new();

    public static List<DiskMetricDto> CollectDrives(IReadOnlyCollection<string> excludedDisks)
    {
        var results = new List<DiskMetricDto>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady) continue;
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Network or DriveType.Removable))
                    continue;

                var mount = drive.Name;
                if (DiskExclusionHelper.IsExcluded(mount, excludedDisks))
                    continue;

                // Skip Linux pseudo filesystems
                var fs = drive.DriveFormat ?? "";
                if (fs.Equals("tmpfs", StringComparison.OrdinalIgnoreCase) ||
                    fs.Equals("devtmpfs", StringComparison.OrdinalIgnoreCase) ||
                    fs.Equals("squashfs", StringComparison.OrdinalIgnoreCase) ||
                    fs.Equals("overlay", StringComparison.OrdinalIgnoreCase) ||
                    mount.StartsWith("/proc", StringComparison.Ordinal) ||
                    mount.StartsWith("/sys", StringComparison.Ordinal) ||
                    mount.StartsWith("/dev", StringComparison.Ordinal))
                    continue;

                var total = drive.TotalSize;
                if (total <= 0) continue;
                var free = drive.AvailableFreeSpace;
                var used = Math.Max(0, total - free);

                results.Add(new DiskMetricDto
                {
                    MountPoint = mount,
                    Filesystem = fs,
                    TotalBytes = total,
                    UsedBytes = used,
                    FreeBytes = free,
                    UsedPercent = Math.Round((double)used / total * 100.0, 2)
                });
            }
            catch
            {
                // Read-only collector: ignore transient drive access failures.
            }
        }
        return results;
    }

    public static List<NetworkMetricDto> CollectNetworkInterfaces()
    {
        var now = DateTime.UtcNow;
        var results = new List<NetworkMetricDto>();

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            try
            {
                var ipProps = nic.GetIPProperties();
                var ipv4 = string.Join(", ", ipProps.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => a.Address.ToString()));
                var ipv6 = string.Join(", ", ipProps.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6)
                    .Select(a => a.Address.ToString()));

                var stats = nic.GetIPStatistics();
                var rxBytes = stats.BytesReceived;
                var txBytes = stats.BytesSent;
                var rxPkts = stats.UnicastPacketsReceived;
                var txPkts = stats.UnicastPacketsSent;

                double rxBps = 0, txBps = 0, rxPps = 0, txPps = 0;
                lock (Sync)
                {
                    if (PrevNet.TryGetValue(nic.Name, out var prev))
                    {
                        var dt = (now - prev.AtUtc).TotalSeconds;
                        if (dt > 0.1)
                        {
                            rxBps = Math.Max(0, (rxBytes - prev.RxBytes) / dt);
                            txBps = Math.Max(0, (txBytes - prev.TxBytes) / dt);
                            rxPps = Math.Max(0, (rxPkts - prev.RxPkts) / dt);
                            txPps = Math.Max(0, (txPkts - prev.TxPkts) / dt);
                        }
                    }
                    PrevNet[nic.Name] = (rxBytes, txBytes, rxPkts, txPkts, now);
                }

                var macBytes = nic.GetPhysicalAddress().GetAddressBytes();
                var mac = macBytes.Length > 0 ? string.Join(":", macBytes.Select(b => b.ToString("X2"))) : string.Empty;

                results.Add(new NetworkMetricDto
                {
                    InterfaceName = nic.Name,
                    MacAddress = mac,
                    Ipv4Addresses = ipv4,
                    Ipv6Addresses = ipv6,
                    LinkSpeedMbps = nic.Speed > 0 ? nic.Speed / 1_000_000 : 0,
                    Status = nic.OperationalStatus.ToString(),
                    RxBytesPerSec = Math.Round(rxBps, 2),
                    TxBytesPerSec = Math.Round(txBps, 2),
                    RxPacketsPerSec = Math.Round(rxPps, 2),
                    TxPacketsPerSec = Math.Round(txPps, 2),
                    RxErrors = stats.IncomingPacketsWithErrors,
                    TxErrors = stats.OutgoingPacketsWithErrors,
                    RxDrops = stats.IncomingPacketsDiscarded,
                    TxDrops = stats.OutgoingPacketsDiscarded
                });
            }
            catch
            {
                // Ignore NICs that disappear or deny stats access.
            }
        }

        return results;
    }

    public static List<ProcessMetricDto> CollectProcesses(Func<int, long>? linuxPrivateBytesReader = null)
    {
        var now = DateTime.UtcNow;
        var cpuCount = Math.Max(1, Environment.ProcessorCount);
        var list = new List<ProcessMetricDto>();
        var alivePids = new HashSet<int>();

        foreach (var proc in Process.GetProcesses())
        {
            using (proc)
            {
                try
                {
                    var pid = proc.Id;
                    alivePids.Add(pid);
                    var ws = proc.WorkingSet64;
                    var privateBytes = linuxPrivateBytesReader is not null
                        ? linuxPrivateBytesReader(pid)
                        : proc.PrivateMemorySize64;

                    double cpuPct = 0;
                    try
                    {
                        var totalCpu = proc.TotalProcessorTime;
                        lock (Sync)
                        {
                            if (PrevProcCpu.TryGetValue(pid, out var prev))
                            {
                                var dt = (now - prev.AtUtc).TotalSeconds;
                                if (dt > 0.1)
                                {
                                    cpuPct = (totalCpu - prev.CpuTime).TotalSeconds / (dt * cpuCount) * 100.0;
                                    cpuPct = Math.Clamp(Math.Round(cpuPct, 2), 0, 100);
                                }
                            }
                            PrevProcCpu[pid] = (totalCpu, now);
                        }
                    }
                    catch
                    {
                        // Protected/system process CPU time may be inaccessible.
                    }

                    var threads = 0;
                    try { threads = proc.Threads.Count; } catch { }

                    list.Add(new ProcessMetricDto
                    {
                        Pid = pid,
                        Name = proc.ProcessName,
                        Username = "",
                        State = "Running",
                        CpuPercent = cpuPct,
                        WorkingSetBytes = ws,
                        PrivateBytes = privateBytes > 0 ? privateBytes : ws,
                        CommandLine = Truncate(proc.ProcessName, Constants.MaxCommandLineLength),
                        ThreadCount = threads
                    });
                }
                catch
                {
                    // Process exited during enumeration.
                }
            }
        }

        lock (Sync)
        {
            foreach (var dead in PrevProcCpu.Keys.Where(k => !alivePids.Contains(k)).ToList())
                PrevProcCpu.Remove(dead);
        }

        return list
            .OrderByDescending(p => p.CpuPercent)
            .ThenByDescending(p => p.WorkingSetBytes)
            .Take(Constants.MaxProcessesPerSnapshot)
            .ToList();
    }

    public static string Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= maxLen ? value : value[..maxLen];
    }
}
