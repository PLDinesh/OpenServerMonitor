using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Agent.Collectors;

public interface ISystemInfoCollector
{
    Task<SystemInfoDto> CollectAsync(CancellationToken cancellationToken = default);
}

public static class SystemInfoParsers
{
    public static List<InstalledPackageDto> ParseDpkgQuery(string output)
    {
        var list = new List<InstalledPackageDto>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Trim().Split('\t');
            if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[0])) continue;
            list.Add(new InstalledPackageDto
            {
                Name = parts[0].Trim(),
                Version = parts[1].Trim(),
                PublisherOrArch = parts.Length >= 3 ? parts[2].Trim() : string.Empty
            });
        }
        return list;
    }

    public static List<InstalledPackageDto> ParseRpmQa(string output) => ParseDpkgQuery(output);

    public static List<PendingUpdateDto> ParseAptUpgradable(string output)
    {
        var list = new List<PendingUpdateDto>();
        foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("Listing...", StringComparison.OrdinalIgnoreCase) || !line.Contains('/'))
                continue;

            // Example: openssl/noble-updates,noble-security 3.0.13-0ubuntu3.4 amd64 [upgradable from: 3.0.13-0ubuntu3.1]
            var slashIdx = line.IndexOf('/');
            var name = line[..slashIdx].Trim();
            var rest = line[(slashIdx + 1)..];
            var tokens = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) continue;

            var repo = tokens[0];
            var available = tokens[1];
            var current = "";
            var fromIdx = line.IndexOf("upgradable from:", StringComparison.OrdinalIgnoreCase);
            if (fromIdx >= 0)
            {
                current = line[(fromIdx + "upgradable from:".Length)..].Trim().TrimEnd(']');
            }

            list.Add(new PendingUpdateDto
            {
                Name = name,
                CurrentVersion = current,
                AvailableVersion = available,
                CategoryOrRepo = repo,
                IsSecurity = repo.Contains("security", StringComparison.OrdinalIgnoreCase)
            });
        }
        return list;
    }

    public static List<PendingUpdateDto> ParseDnfCheckUpdate(string output)
    {
        var list = new List<PendingUpdateDto>();
        foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) ||
                line.StartsWith("Last metadata", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Obsoleting", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Security:", StringComparison.OrdinalIgnoreCase))
                continue;

            // Example: openssl.x86_64    1:3.0.7-27.el9    baseos
            var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 3) continue;

            list.Add(new PendingUpdateDto
            {
                Name = tokens[0],
                AvailableVersion = tokens[1],
                CategoryOrRepo = tokens[2],
                IsSecurity = tokens[2].Contains("security", StringComparison.OrdinalIgnoreCase)
            });
        }
        return list;
    }

    public static async Task<string> RunReadOnlyCommandAsync(string fileName, string arguments, int timeoutMs = 15_000, CancellationToken ct = default)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return string.Empty;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);

            var output = await proc.StandardOutput.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            return output;
        }
        catch
        {
            return string.Empty;
        }
    }
}

/// <summary>
/// Strictly read-only Windows hardware, OS, installed apps, HotFix updates, and cached pending updates collector.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSystemInfoCollector(ILogger<WindowsSystemInfoCollector> logger) : ISystemInfoCollector
{
    public async Task<SystemInfoDto> CollectAsync(CancellationToken cancellationToken = default)
    {
        var dto = new SystemInfoDto
        {
            CollectedAtUtc = DateTime.UtcNow,
            LogicalCores = Environment.ProcessorCount,
            PhysicalCores = Environment.ProcessorCount,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            UptimeSeconds = Environment.TickCount64 / 1000L,
            PackageManager = "windows-registry",
            OsName = "Windows",
            OsVersion = RuntimeInformation.OSDescription,
            KernelVersion = Environment.OSVersion.Version.ToString()
        };

        try
        {
            using var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", writable: false);
            var cpuName = cpuKey?.GetValue("ProcessorNameString")?.ToString();
            if (!string.IsNullOrWhiteSpace(cpuName))
                dto.CpuModel = cpuName.Trim();
        }
        catch (Exception ex) { logger.LogDebug(ex, "Unable to read CPU model from registry"); }

        try
        {
            using var osKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", writable: false);
            if (osKey is not null)
            {
                var productName = osKey.GetValue("ProductName")?.ToString() ?? "Windows";
                var displayVer = osKey.GetValue("DisplayVersion")?.ToString() ?? osKey.GetValue("ReleaseId")?.ToString() ?? "";
                var build = osKey.GetValue("CurrentBuild")?.ToString() ?? "";
                var ubr = osKey.GetValue("UBR")?.ToString() ?? "";
                dto.OsName = string.IsNullOrWhiteSpace(displayVer) ? productName : $"{productName} {displayVer}";
                dto.OsVersion = string.IsNullOrWhiteSpace(build) ? dto.OsVersion : (string.IsNullOrWhiteSpace(ubr) ? build : $"{build}.{ubr}");
            }
        }
        catch (Exception ex) { logger.LogDebug(ex, "Unable to read OS version from registry"); }

        dto.InstalledPackages = ReadInstalledAppsFromRegistry();
        dto.DeployedUpdates = await ReadHotFixesAsync(cancellationToken);
        dto.PendingUpdates = await ReadCachedPendingUpdatesAsync(cancellationToken);
        return dto;
    }

    private static List<InstalledPackageDto> ReadInstalledAppsFromRegistry()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<InstalledPackageDto>();
        string[] paths =
        [
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        ];

        foreach (var path in paths)
        {
            try
            {
                using var root = Registry.LocalMachine.OpenSubKey(path, writable: false);
                if (root is null) continue;
                foreach (var subName in root.GetSubKeyNames())
                {
                    try
                    {
                        using var sub = root.OpenSubKey(subName, writable: false);
                        var name = sub?.GetValue("DisplayName")?.ToString()?.Trim();
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        var version = sub?.GetValue("DisplayVersion")?.ToString()?.Trim() ?? "";
                        var key = $"{name}|{version}";
                        if (!seen.Add(key)) continue;

                        results.Add(new InstalledPackageDto
                        {
                            Name = name,
                            Version = version,
                            PublisherOrArch = sub?.GetValue("Publisher")?.ToString()?.Trim() ?? "",
                            InstallDate = sub?.GetValue("InstallDate")?.ToString()?.Trim() ?? ""
                        });
                    }
                    catch { }
                }
            }
            catch { }
        }

        return results.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static async Task<List<DeployedUpdateDto>> ReadHotFixesAsync(CancellationToken ct)
    {
        const string psCmd = "-NoProfile -NonInteractive -Command \"Get-HotFix | Select-Object HotFixID,Description,@{N='InstalledOn';E={if($_.InstalledOn){$_.InstalledOn.ToString('yyyy-MM-dd')}else{''}}},InstalledBy | ConvertTo-Json -Compress\"";
        var json = await SystemInfoParsers.RunReadOnlyCommandAsync("powershell.exe", psCmd, 15_000, ct);
        if (string.IsNullOrWhiteSpace(json)) return [];

        try
        {
            using var doc = JsonDocument.Parse(json);
            var list = new List<DeployedUpdateDto>();
            var items = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().ToList()
                : [doc.RootElement];

            foreach (var item in items)
            {
                var id = item.TryGetProperty("HotFixID", out var h) ? h.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(id)) continue;
                list.Add(new DeployedUpdateDto
                {
                    HotFixId = id,
                    Description = item.TryGetProperty("Description", out var d) ? d.GetString() ?? "" : "",
                    InstalledOn = item.TryGetProperty("InstalledOn", out var o) ? o.GetString() ?? "" : "",
                    InstalledBy = item.TryGetProperty("InstalledBy", out var b) ? b.GetString() ?? "" : ""
                });
            }
            return list.OrderByDescending(x => x.InstalledOn).ToList();
        }
        catch { return []; }
    }

    private static async Task<List<PendingUpdateDto>> ReadCachedPendingUpdatesAsync(CancellationToken ct)
    {
        // Strictly offline local cache query (Online = $false): never contacts Microsoft or downloads anything.
        const string psCmd = "-NoProfile -NonInteractive -Command \"$s = New-Object -ComObject Microsoft.Update.Session; $q = $s.CreateUpdateSearcher(); $q.Online = $false; $r = $q.Search('IsInstalled=0 and IsHidden=0'); $r.Updates | Select-Object Title,@{N='Category';E={($_.Categories | Select-Object -First 1 -ExpandProperty Name)}} | ConvertTo-Json -Compress\"";
        var json = await SystemInfoParsers.RunReadOnlyCommandAsync("powershell.exe", psCmd, 20_000, ct);
        if (string.IsNullOrWhiteSpace(json)) return [];

        try
        {
            using var doc = JsonDocument.Parse(json);
            var list = new List<PendingUpdateDto>();
            var items = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().ToList()
                : [doc.RootElement];

            foreach (var item in items)
            {
                var title = item.TryGetProperty("Title", out var t) ? t.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(title)) continue;
                var cat = item.TryGetProperty("Category", out var c) ? c.GetString() ?? "" : "";
                list.Add(new PendingUpdateDto
                {
                    Name = title,
                    CategoryOrRepo = cat,
                    IsSecurity = title.Contains("Security", StringComparison.OrdinalIgnoreCase) ||
                                 cat.Contains("Security", StringComparison.OrdinalIgnoreCase)
                });
            }
            return list;
        }
        catch { return []; }
    }
}

/// <summary>
/// Strictly read-only Linux CPU, OS, kernel, dpkg/rpm package inventory, and cached pending updates collector.
/// </summary>
public sealed class LinuxSystemInfoCollector : ISystemInfoCollector
{
    public async Task<SystemInfoDto> CollectAsync(CancellationToken cancellationToken = default)
    {
        var dto = new SystemInfoDto
        {
            CollectedAtUtc = DateTime.UtcNow,
            LogicalCores = Environment.ProcessorCount,
            PhysicalCores = Environment.ProcessorCount,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            OsName = "Linux",
            OsVersion = RuntimeInformation.OSDescription
        };

        try
        {
            if (File.Exists("/proc/cpuinfo"))
            {
                foreach (var line in await File.ReadAllLinesAsync("/proc/cpuinfo", cancellationToken))
                {
                    if (line.StartsWith("model name", StringComparison.OrdinalIgnoreCase))
                    {
                        var idx = line.IndexOf(':');
                        if (idx > 0)
                        {
                            dto.CpuModel = line[(idx + 1)..].Trim();
                            break;
                        }
                    }
                }
            }
        }
        catch { }

        try
        {
            if (File.Exists("/etc/os-release"))
            {
                foreach (var line in await File.ReadAllLinesAsync("/etc/os-release", cancellationToken))
                {
                    if (line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal))
                        dto.OsName = line["PRETTY_NAME=".Length..].Trim().Trim('"');
                    else if (line.StartsWith("VERSION_ID=", StringComparison.Ordinal))
                        dto.OsVersion = line["VERSION_ID=".Length..].Trim().Trim('"');
                }
            }
        }
        catch { }

        try
        {
            if (File.Exists("/proc/uptime"))
            {
                var txt = await File.ReadAllTextAsync("/proc/uptime", cancellationToken);
                var first = txt.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (double.TryParse(first, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var secs))
                    dto.UptimeSeconds = (long)secs;
            }
        }
        catch { }

        dto.KernelVersion = (await SystemInfoParsers.RunReadOnlyCommandAsync("uname", "-r", 5_000, cancellationToken)).Trim();

        // Auto-detect Debian/Ubuntu (dpkg/apt) or RHEL/Fedora/Alma (rpm/dnf)
        var dpkgOut = await SystemInfoParsers.RunReadOnlyCommandAsync("dpkg-query", "-W -f='${Package}\\t${Version}\\t${Architecture}\\n'", 20_000, cancellationToken);
        if (!string.IsNullOrWhiteSpace(dpkgOut))
        {
            dto.PackageManager = "dpkg/apt";
            dto.InstalledPackages = SystemInfoParsers.ParseDpkgQuery(dpkgOut);
            var aptOut = await SystemInfoParsers.RunReadOnlyCommandAsync("apt", "list --upgradable", 20_000, cancellationToken);
            dto.PendingUpdates = SystemInfoParsers.ParseAptUpgradable(aptOut);
        }
        else
        {
            var rpmOut = await SystemInfoParsers.RunReadOnlyCommandAsync("rpm", "-qa --qf '%{NAME}\\t%{VERSION}-%{RELEASE}\\t%{ARCH}\\n'", 20_000, cancellationToken);
            if (!string.IsNullOrWhiteSpace(rpmOut))
            {
                dto.PackageManager = "rpm/dnf";
                dto.InstalledPackages = SystemInfoParsers.ParseRpmQa(rpmOut);
                var dnfOut = await SystemInfoParsers.RunReadOnlyCommandAsync("dnf", "check-update --cacheonly -q", 20_000, cancellationToken);
                dto.PendingUpdates = SystemInfoParsers.ParseDnfCheckUpdate(dnfOut);
            }
        }

        return dto;
    }
}
