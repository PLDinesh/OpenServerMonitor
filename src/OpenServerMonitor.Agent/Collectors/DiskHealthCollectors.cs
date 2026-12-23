using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Agent.Collectors;

public interface IDiskHealthCollector
{
    Task<List<PhysicalDiskHealthDto>> CollectAsync(CancellationToken cancellationToken = default);
}

public static class DiskHealthParsers
{
    private const long NvmeDataUnitBytes = 512_000L; // 1 data unit = 1000 * 512 bytes

    public static string FormatMediumLabel(string? busType, string? mediaType)
    {
        var bus = (busType ?? string.Empty).Trim().ToUpperInvariant();
        var media = (mediaType ?? string.Empty).Trim().ToUpperInvariant();

        if (bus is "SD" or "MMC" || media == "SDCARD")
            return "SD Card";

        if (bus == "VIRTUAL" || media == "VIRTUAL")
            return "Virtual Disk";

        if (bus == "NVME")
            return "NVMe SSD";

        if (bus == "USB")
        {
            return media switch
            {
                "SSD" => "USB SSD",
                "HDD" => "USB HDD",
                _ => "USB Drive"
            };
        }

        if (bus is "SATA" or "SAS" or "RAID" or "SCSI")
        {
            if (media is "SSD" or "HDD")
                return $"{bus} {media}";
            return $"{bus} Disk";
        }

        if (media == "SSD") return "SSD";
        if (media == "HDD") return "HDD";

        return "Unknown Disk";
    }

    public static List<PhysicalDiskHealthDto> ParseWindowsStorageJson(string json, DateTime collectedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];

        try
        {
            using var doc = JsonDocument.Parse(json);
            var items = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().ToList()
                : doc.RootElement.ValueKind == JsonValueKind.Object
                    ? [doc.RootElement]
                    : [];

            var results = new List<PhysicalDiskHealthDto>();
            foreach (var item in items)
            {
                var devId = GetString(item, "DeviceId");
                if (string.IsNullOrWhiteSpace(devId)) continue;

                var busType = NormalizeWindowsBusType(GetString(item, "BusType"));
                var mediaType = NormalizeWindowsMediaType(GetString(item, "MediaType"), busType);
                var rawHealth = GetString(item, "HealthStatus");
                var health = rawHealth.ToLowerInvariant() switch
                {
                    "healthy" => "Healthy",
                    "warning" => "Warning",
                    "unhealthy" or "critical" => "Critical",
                    _ => "Unavailable"
                };

                var wear = GetDouble(item, "Wear");
                double? lifeRemaining = wear.HasValue && wear.Value >= 0 && wear.Value <= 100
                    ? Math.Round(Math.Clamp(100.0 - wear.Value, 0, 100), 1)
                    : null;

                var temp = GetDouble(item, "Temperature");
                if (temp.HasValue && (temp.Value <= -50 || temp.Value > 150))
                    temp = null;

                var poh = GetLong(item, "PowerOnHours");
                var readErrors = GetLong(item, "ReadErrorsUncorrected");
                var writeErrors = GetLong(item, "WriteErrorsUncorrected");
                long? mediaErrors = null;
                if (readErrors.HasValue || writeErrors.HasValue)
                    mediaErrors = (readErrors ?? 0) + (writeErrors ?? 0);

                var smartSupported = lifeRemaining.HasValue || temp.HasValue || poh.HasValue || health != "Unavailable";

                var mountPoints = new List<string>();
                if (item.TryGetProperty("MountPoints", out var mpElem))
                {
                    if (mpElem.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var m in mpElem.EnumerateArray())
                        {
                            var ms = m.GetString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(ms))
                                mountPoints.Add(ms);
                        }
                    }
                    else if (mpElem.ValueKind == JsonValueKind.String)
                    {
                        var ms = mpElem.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(ms))
                            mountPoints.Add(ms);
                    }
                }

                results.Add(new PhysicalDiskHealthDto
                {
                    DeviceId = devId.StartsWith("PhysicalDrive", StringComparison.OrdinalIgnoreCase)
                        ? devId
                        : $"PhysicalDrive{devId}",
                    Model = GetString(item, "FriendlyName"),
                    SerialNumber = GetString(item, "SerialNumber").Trim(),
                    FirmwareVersion = GetString(item, "FirmwareVersion").Trim(),
                    SizeBytes = GetLong(item, "Size") ?? 0,
                    BusType = busType,
                    MediaType = mediaType,
                    MediumLabel = FormatMediumLabel(busType, mediaType),
                    MountPoints = mountPoints.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    SmartSupported = smartSupported,
                    HealthStatus = health,
                    LifeRemainingPercent = lifeRemaining,
                    TemperatureC = temp,
                    PowerOnHours = poh,
                    MediaErrors = mediaErrors,
                    DataSource = "windows-storage-cim",
                    CollectedAtUtc = collectedAtUtc
                });
            }

            return results;
        }
        catch
        {
            return [];
        }
    }

    public static List<PhysicalDiskHealthDto> ParseLsblkJson(string json, DateTime collectedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("blockdevices", out var devs) || devs.ValueKind != JsonValueKind.Array)
                return [];

            var results = new List<PhysicalDiskHealthDto>();
            foreach (var dev in devs.EnumerateArray())
            {
                var type = GetString(dev, "type");
                if (!type.Equals("disk", StringComparison.OrdinalIgnoreCase))
                    continue;

                var name = GetString(dev, "name");
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (name.StartsWith("loop", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("ram", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("zram", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("sr", StringComparison.OrdinalIgnoreCase))
                    continue;

                var tran = GetString(dev, "tran");
                var subsystems = GetString(dev, "subsystems");
                var rota = GetBool(dev, "rota");
                var size = GetLong(dev, "size") ?? 0;

                var (busType, mediaType) = ClassifyLinuxDisk(name, tran, subsystems, rota);

                var mounts = new HashSet<string>(StringComparer.Ordinal);
                CollectLsblkMountPoints(dev, mounts);

                results.Add(new PhysicalDiskHealthDto
                {
                    DeviceId = name.StartsWith("/dev/", StringComparison.Ordinal) ? name : $"/dev/{name}",
                    Model = GetString(dev, "model").Trim(),
                    SerialNumber = GetString(dev, "serial").Trim(),
                    SizeBytes = size,
                    BusType = busType,
                    MediaType = mediaType,
                    MediumLabel = FormatMediumLabel(busType, mediaType),
                    MountPoints = mounts.OrderBy(m => m, StringComparer.Ordinal).ToList(),
                    SmartSupported = false,
                    HealthStatus = "Unavailable",
                    DataSource = "lsblk",
                    CollectedAtUtc = collectedAtUtc
                });
            }

            return results;
        }
        catch
        {
            return [];
        }
    }

    public static bool ApplySmartctlJson(PhysicalDiskHealthDto disk, string smartctlJson)
    {
        if (string.IsNullOrWhiteSpace(smartctlJson)) return false;

        try
        {
            using var doc = JsonDocument.Parse(smartctlJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            var updated = false;

            if (string.IsNullOrWhiteSpace(disk.Model))
            {
                var model = GetString(root, "model_name");
                if (!string.IsNullOrWhiteSpace(model)) disk.Model = model.Trim();
            }
            if (string.IsNullOrWhiteSpace(disk.SerialNumber))
            {
                var serial = GetString(root, "serial_number");
                if (!string.IsNullOrWhiteSpace(serial)) disk.SerialNumber = serial.Trim();
            }
            if (string.IsNullOrWhiteSpace(disk.FirmwareVersion))
            {
                var fw = GetString(root, "firmware_version");
                if (!string.IsNullOrWhiteSpace(fw)) disk.FirmwareVersion = fw.Trim();
            }

            if (root.TryGetProperty("smart_status", out var ss) && ss.TryGetProperty("passed", out var passed) &&
                passed.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                disk.SmartSupported = true;
                disk.HealthStatus = passed.GetBoolean() ? "Healthy" : "Critical";
                updated = true;
            }

            if (root.TryGetProperty("temperature", out var tempObj) && tempObj.ValueKind == JsonValueKind.Object)
            {
                var cur = GetDouble(tempObj, "current");
                if (cur.HasValue && cur.Value > -50 && cur.Value < 150)
                {
                    disk.TemperatureC = cur.Value;
                    disk.SmartSupported = true;
                    updated = true;
                }
            }

            if (root.TryGetProperty("power_on_time", out var potObj) && potObj.ValueKind == JsonValueKind.Object)
            {
                var hrs = GetLong(potObj, "hours");
                if (hrs.HasValue)
                {
                    disk.PowerOnHours = hrs.Value;
                    disk.SmartSupported = true;
                    updated = true;
                }
            }

            var pcc = GetLong(root, "power_cycle_count");
            if (pcc.HasValue)
            {
                disk.PowerCycleCount = pcc.Value;
                disk.SmartSupported = true;
                updated = true;
            }

            // NVMe SMART health log
            if (root.TryGetProperty("nvme_smart_health_information_log", out var nvme) && nvme.ValueKind == JsonValueKind.Object)
            {
                disk.SmartSupported = true;
                updated = true;

                var pctUsed = GetDouble(nvme, "percentage_used");
                if (pctUsed.HasValue)
                    disk.LifeRemainingPercent = Math.Round(Math.Clamp(100.0 - pctUsed.Value, 0, 100), 1);

                var spare = GetDouble(nvme, "available_spare");
                if (spare.HasValue)
                    disk.AvailableSparePercent = Math.Round(Math.Clamp(spare.Value, 0, 100), 1);

                var duw = GetLong(nvme, "data_units_written");
                if (duw.HasValue)
                    disk.TotalBytesWritten = duw.Value * NvmeDataUnitBytes;

                var dur = GetLong(nvme, "data_units_read");
                if (dur.HasValue)
                    disk.TotalBytesRead = dur.Value * NvmeDataUnitBytes;

                var temp = GetDouble(nvme, "temperature");
                if (temp.HasValue && temp.Value > -50 && temp.Value < 150)
                    disk.TemperatureC = temp.Value;

                var poh = GetLong(nvme, "power_on_hours");
                if (poh.HasValue)
                    disk.PowerOnHours = poh.Value;

                var cycles = GetLong(nvme, "power_cycles");
                if (cycles.HasValue)
                    disk.PowerCycleCount = cycles.Value;

                var mediaErr = GetLong(nvme, "media_errors");
                if (mediaErr.HasValue)
                    disk.MediaErrors = mediaErr.Value;

                var critWarn = GetLong(nvme, "critical_warning");
                if (critWarn.HasValue && critWarn.Value > 0 && disk.HealthStatus != "Critical")
                    disk.HealthStatus = "Warning";
            }

            // ATA / SATA SMART attributes table
            if (root.TryGetProperty("ata_smart_attributes", out var ata) &&
                ata.TryGetProperty("table", out var table) &&
                table.ValueKind == JsonValueKind.Array)
            {
                foreach (var attr in table.EnumerateArray())
                {
                    var id = GetLong(attr, "id");
                    if (!id.HasValue) continue;
                    var attrName = GetString(attr, "name");
                    var normVal = GetDouble(attr, "value");
                    long? rawVal = null;
                    if (attr.TryGetProperty("raw", out var rawObj) && rawObj.ValueKind == JsonValueKind.Object)
                        rawVal = GetLong(rawObj, "value");

                    switch (id.Value)
                    {
                        case 5: // Reallocated_Sector_Ct
                            if (rawVal.HasValue) { disk.ReallocatedSectors = rawVal.Value; updated = true; }
                            break;
                        case 9: // Power_On_Hours
                            if (rawVal.HasValue && !disk.PowerOnHours.HasValue) { disk.PowerOnHours = rawVal.Value; updated = true; }
                            break;
                        case 12: // Power_Cycle_Count
                            if (rawVal.HasValue && !disk.PowerCycleCount.HasValue) { disk.PowerCycleCount = rawVal.Value; updated = true; }
                            break;
                        case 190: // Airflow_Temperature_Cel
                        case 194: // Temperature_Celsius
                            if (!disk.TemperatureC.HasValue && rawVal.HasValue)
                            {
                                var t = rawVal.Value & 0xFF;
                                if (t > 0 && t < 150) { disk.TemperatureC = t; updated = true; }
                            }
                            break;
                        case 197: // Current_Pending_Sector
                            if (rawVal.HasValue) { disk.PendingSectors = rawVal.Value; updated = true; }
                            break;
                        case 198: // Offline_Uncorrectable
                            if (rawVal.HasValue && !disk.MediaErrors.HasValue) { disk.MediaErrors = rawVal.Value; updated = true; }
                            break;
                        case 177: // Wear_Leveling_Count
                        case 202: // Percent_Lifetime_Remain
                        case 231: // SSD_Life_Left
                        case 233: // Media_Wearout_Indicator
                            if (!disk.LifeRemainingPercent.HasValue)
                            {
                                if (attrName.Contains("Used", StringComparison.OrdinalIgnoreCase) && rawVal is >= 0 and <= 100)
                                {
                                    disk.LifeRemainingPercent = Math.Round(100.0 - rawVal.Value, 1);
                                    updated = true;
                                }
                                else if (normVal is >= 0 and <= 100)
                                {
                                    disk.LifeRemainingPercent = Math.Round(normVal.Value, 1);
                                    updated = true;
                                }
                            }
                            break;
                        case 241: // Total_LBAs_Written
                            if (rawVal.HasValue && !disk.TotalBytesWritten.HasValue)
                            {
                                disk.TotalBytesWritten = ScaleAtaBytesAttribute(rawVal.Value, attrName);
                                updated = true;
                            }
                            break;
                        case 242: // Total_LBAs_Read
                            if (rawVal.HasValue && !disk.TotalBytesRead.HasValue)
                            {
                                disk.TotalBytesRead = ScaleAtaBytesAttribute(rawVal.Value, attrName);
                                updated = true;
                            }
                            break;
                    }
                }
                if (updated) disk.SmartSupported = true;
            }

            if (updated)
            {
                if (disk.HealthStatus == "Healthy")
                {
                    var degraded = (disk.LifeRemainingPercent.HasValue && disk.LifeRemainingPercent.Value <= 15) ||
                                   (disk.ReallocatedSectors.HasValue && disk.ReallocatedSectors.Value > 0) ||
                                   (disk.PendingSectors.HasValue && disk.PendingSectors.Value > 0) ||
                                   (disk.MediaErrors.HasValue && disk.MediaErrors.Value > 0);
                    if (degraded) disk.HealthStatus = "Warning";
                }

                disk.DataSource = string.IsNullOrWhiteSpace(disk.DataSource)
                    ? "smartctl"
                    : disk.DataSource.Contains("smartctl", StringComparison.OrdinalIgnoreCase)
                        ? disk.DataSource
                        : $"{disk.DataSource}+smartctl";
            }

            return updated;
        }
        catch
        {
            return false;
        }
    }

    public static bool ApplyNvmeSmartLogJson(PhysicalDiskHealthDto disk, string nvmeJson)
    {
        if (string.IsNullOrWhiteSpace(nvmeJson)) return false;

        try
        {
            using var doc = JsonDocument.Parse(nvmeJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            var pctUsed = GetDouble(root, "percent_used");
            if (pctUsed.HasValue)
                disk.LifeRemainingPercent = Math.Round(Math.Clamp(100.0 - pctUsed.Value, 0, 100), 1);

            var availSpare = GetDouble(root, "avail_spare");
            if (availSpare.HasValue)
                disk.AvailableSparePercent = Math.Round(Math.Clamp(availSpare.Value, 0, 100), 1);

            var duw = GetLong(root, "data_units_written");
            if (duw.HasValue)
                disk.TotalBytesWritten = duw.Value * NvmeDataUnitBytes;

            var dur = GetLong(root, "data_units_read");
            if (dur.HasValue)
                disk.TotalBytesRead = dur.Value * NvmeDataUnitBytes;

            var temp = GetDouble(root, "temperature");
            if (temp.HasValue)
            {
                var celsius = temp.Value > 200 ? temp.Value - 273.15 : temp.Value;
                if (celsius > -50 && celsius < 150)
                    disk.TemperatureC = Math.Round(celsius, 1);
            }

            var poh = GetLong(root, "power_on_hours");
            if (poh.HasValue) disk.PowerOnHours = poh.Value;

            var cycles = GetLong(root, "power_cycles");
            if (cycles.HasValue) disk.PowerCycleCount = cycles.Value;

            var mediaErr = GetLong(root, "media_errors");
            if (mediaErr.HasValue) disk.MediaErrors = mediaErr.Value;

            var critWarn = GetLong(root, "critical_warning") ?? 0;

            disk.SmartSupported = true;
            if (critWarn > 0 || (disk.LifeRemainingPercent.HasValue && disk.LifeRemainingPercent.Value <= 15) || (disk.MediaErrors ?? 0) > 0)
                disk.HealthStatus = "Warning";
            else
                disk.HealthStatus = "Healthy";

            disk.DataSource = string.IsNullOrWhiteSpace(disk.DataSource)
                ? "nvme-cli"
                : disk.DataSource.Contains("nvme-cli", StringComparison.OrdinalIgnoreCase)
                    ? disk.DataSource
                    : $"{disk.DataSource}+nvme-cli";

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static (string BusType, string MediaType) ClassifyLinuxDisk(string name, string tran, string subsystems, bool? rota)
    {
        var lowerName = name.ToLowerInvariant();
        var lowerTran = tran.ToLowerInvariant();
        var lowerSub = subsystems.ToLowerInvariant();

        if (lowerName.StartsWith("mmcblk", StringComparison.Ordinal) || lowerSub.Contains("mmc", StringComparison.Ordinal))
            return ("SD", "SDCard");

        if (lowerName.StartsWith("nvme", StringComparison.Ordinal) || lowerTran == "nvme")
            return ("NVMe", "SSD");

        if (lowerName.StartsWith("vd", StringComparison.Ordinal) ||
            lowerName.StartsWith("xvd", StringComparison.Ordinal) ||
            lowerSub.Contains("virtio", StringComparison.Ordinal) ||
            lowerSub.Contains("xen", StringComparison.Ordinal))
            return ("Virtual", "Virtual");

        var bus = lowerTran switch
        {
            "sata" => "SATA",
            "sas" => "SAS",
            "usb" => "USB",
            "scsi" => "SCSI",
            "ata" => "SATA",
            _ => "Unknown"
        };

        var media = rota switch
        {
            false => "SSD",
            true => "HDD",
            _ => "Unknown"
        };

        return (bus, media);
    }

    private static void CollectLsblkMountPoints(JsonElement node, HashSet<string> mounts)
    {
        if (node.TryGetProperty("mountpoints", out var mps) && mps.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in mps.EnumerateArray())
            {
                var s = m.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(s) && s != "[SWAP]")
                    mounts.Add(s);
            }
        }
        else if (node.TryGetProperty("mountpoint", out var mp) && mp.ValueKind == JsonValueKind.String)
        {
            var s = mp.GetString()?.Trim();
            if (!string.IsNullOrWhiteSpace(s) && s != "[SWAP]")
                mounts.Add(s);
        }

        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in children.EnumerateArray())
                CollectLsblkMountPoints(child, mounts);
        }
    }

    private static string NormalizeWindowsBusType(string? raw)
    {
        var s = (raw ?? string.Empty).Trim();
        return s.ToUpperInvariant() switch
        {
            "NVME" => "NVMe",
            "SATA" => "SATA",
            "SAS" => "SAS",
            "USB" => "USB",
            "SD" => "SD",
            "MMC" => "MMC",
            "RAID" => "RAID",
            "VIRTUAL" or "FILE BACKED VIRTUAL" or "SPACES" => "Virtual",
            "" or "UNKNOWN" => "Unknown",
            _ => s
        };
    }

    private static string NormalizeWindowsMediaType(string? raw, string normalizedBus)
    {
        if (normalizedBus is "SD" or "MMC") return "SDCard";
        if (normalizedBus == "Virtual") return "Virtual";
        if (normalizedBus == "NVMe") return "SSD";

        return (raw ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "SSD" => "SSD",
            "HDD" => "HDD",
            "SCM" => "SSD",
            _ => "Unknown"
        };
    }

    private static long ScaleAtaBytesAttribute(long raw, string attrName)
    {
        if (attrName.Contains("32MiB", StringComparison.OrdinalIgnoreCase))
            return raw * 32L * 1024L * 1024L;
        if (attrName.Contains("GiB", StringComparison.OrdinalIgnoreCase))
            return raw * 1024L * 1024L * 1024L;
        return raw * 512L;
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

    private static long? GetLong(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l)) return l;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ls)) return ls;
        return null;
    }

    private static double? GetDouble(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return d;
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ds)) return ds;
        return null;
    }

    private static bool? GetBool(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => v.TryGetInt32(out var i) ? i != 0 : null,
            JsonValueKind.String => bool.TryParse(v.GetString(), out var b) ? b : (v.GetString() == "1" ? true : v.GetString() == "0" ? false : null),
            _ => null
        };
    }
}

/// <summary>
/// Strictly read-only Windows physical disk medium classification and S.M.A.R.T. health collector.
/// Uses built-in Storage CIM cmdlets and optionally enriches with smartctl if installed.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDiskHealthCollector(ILogger<WindowsDiskHealthCollector> logger) : IDiskHealthCollector
{
    public async Task<List<PhysicalDiskHealthDto>> CollectAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        const string psScript =
            "-NoProfile -NonInteractive -Command \"" +
            "$map = @{}; " +
            "try { Get-Disk | ForEach-Object { $dn = [string]$_.Number; $letters = @(Get-Partition -DiskNumber $_.Number -ErrorAction SilentlyContinue | Where-Object { $_.DriveLetter } | ForEach-Object { '{0}:\\' -f $_.DriveLetter }); $map[$dn] = $letters } } catch {}; " +
            "$disks = @(Get-PhysicalDisk -ErrorAction SilentlyContinue | ForEach-Object { " +
            "$rc = $null; try { $rc = $_ | Get-StorageReliabilityCounter -ErrorAction SilentlyContinue } catch {}; " +
            "[pscustomobject]@{ " +
            "DeviceId = [string]$_.DeviceId; " +
            "FriendlyName = [string]$_.FriendlyName; " +
            "SerialNumber = [string]$_.SerialNumber; " +
            "FirmwareVersion = [string]$_.FirmwareVersion; " +
            "Size = $_.Size; " +
            "BusType = [string]$_.BusType; " +
            "MediaType = [string]$_.MediaType; " +
            "HealthStatus = [string]$_.HealthStatus; " +
            "Wear = if($rc){$rc.Wear}else{$null}; " +
            "Temperature = if($rc){$rc.Temperature}else{$null}; " +
            "PowerOnHours = if($rc){$rc.PowerOnHours}else{$null}; " +
            "ReadErrorsUncorrected = if($rc){$rc.ReadErrorsUncorrected}else{$null}; " +
            "WriteErrorsUncorrected = if($rc){$rc.WriteErrorsUncorrected}else{$null}; " +
            "MountPoints = if($map.ContainsKey([string]$_.DeviceId)){$map[[string]$_.DeviceId]}else{@()} " +
            "} }); " +
            "$disks | ConvertTo-Json -Depth 4 -Compress\"";

        var json = await SystemInfoParsers.RunReadOnlyCommandAsync("powershell.exe", psScript, 20_000, cancellationToken);
        var results = DiskHealthParsers.ParseWindowsStorageJson(json, now);

        var smartctlPath = ResolveSmartctlPath();
        if (smartctlPath is not null)
        {
            foreach (var disk in results)
            {
                if (disk.BusType.Equals("Virtual", StringComparison.OrdinalIgnoreCase)) continue;
                var idx = new string(disk.DeviceId.Where(char.IsDigit).ToArray());
                if (string.IsNullOrEmpty(idx)) continue;

                try
                {
                    var smartJson = await SystemInfoParsers.RunReadOnlyCommandAsync(
                        smartctlPath, $"--json=c -H -A -i /dev/pd{idx}", 10_000, cancellationToken);
                    DiskHealthParsers.ApplySmartctlJson(disk, smartJson);
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Optional smartctl enrichment failed for {DeviceId}", disk.DeviceId);
                }
            }
        }

        return results;
    }

    private static string? ResolveSmartctlPath()
    {
        var defaultPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "smartmontools", "bin", "smartctl.exe");
        if (File.Exists(defaultPath)) return defaultPath;

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), "smartctl.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }
}

/// <summary>
/// Strictly read-only Linux physical disk medium classification and S.M.A.R.T. health collector.
/// Uses lsblk and enriches with smartctl or nvme-cli when available.
/// </summary>
public sealed class LinuxDiskHealthCollector(ILogger<LinuxDiskHealthCollector> logger) : IDiskHealthCollector
{
    public async Task<List<PhysicalDiskHealthDto>> CollectAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var json = await SystemInfoParsers.RunReadOnlyCommandAsync(
            "lsblk", "-J -b -o NAME,TYPE,MODEL,SERIAL,SIZE,ROTA,TRAN,SUBSYSTEMS,MOUNTPOINTS", 10_000, cancellationToken);

        if (string.IsNullOrWhiteSpace(json))
        {
            // Fallback for older util-linux without MOUNTPOINTS column
            json = await SystemInfoParsers.RunReadOnlyCommandAsync(
                "lsblk", "-J -b -o NAME,TYPE,MODEL,SERIAL,SIZE,ROTA,TRAN,SUBSYSTEMS,MOUNTPOINT", 10_000, cancellationToken);
        }

        var results = DiskHealthParsers.ParseLsblkJson(json, now);

        foreach (var disk in results)
        {
            if (disk.BusType.Equals("Virtual", StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                var smartJson = await SystemInfoParsers.RunReadOnlyCommandAsync(
                    "smartctl", $"--json=c -H -A -i {disk.DeviceId}", 10_000, cancellationToken);
                var applied = DiskHealthParsers.ApplySmartctlJson(disk, smartJson);

                if (!applied && disk.BusType.Equals("NVMe", StringComparison.OrdinalIgnoreCase))
                {
                    var nvmeJson = await SystemInfoParsers.RunReadOnlyCommandAsync(
                        "nvme", $"smart-log {disk.DeviceId} -o json", 10_000, cancellationToken);
                    DiskHealthParsers.ApplyNvmeSmartLogJson(disk, nvmeJson);
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Unable to collect SMART health for {DeviceId}", disk.DeviceId);
            }
        }

        return results;
    }
}
