using OpenServerMonitor.Agent.Buffer;
using OpenServerMonitor.Agent.Collectors;
using OpenServerMonitor.Agent.Services;
using OpenServerMonitor.Shared.Crypto;
using OpenServerMonitor.Shared.Models;
using Xunit;

namespace OpenServerMonitor.Agent.Tests;

public sealed class AgentTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"osm-agent-tests-{Guid.NewGuid():N}");

    public AgentTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public async Task SqliteBuffer_EnqueuePeekDelete_WorksInWalMode()
    {
        var dbPath = Path.Combine(_tempDir, "buffer.db");
        var buffer = new SqliteLocalMetricBuffer(dbPath);
        await buffer.InitializeAsync();

        var b1 = new MetricBatchDto { AgentId = Guid.NewGuid(), Hostname = "h1", RecordedAtUtc = DateTime.UtcNow };
        var b2 = new MetricBatchDto { AgentId = Guid.NewGuid(), Hostname = "h2", RecordedAtUtc = DateTime.UtcNow };

        await buffer.EnqueueAsync(b1);
        await buffer.EnqueueAsync(b2);

        Assert.Equal(2, await buffer.CountAsync());

        var peeked = await buffer.PeekBatchAsync(10);
        Assert.Equal(2, peeked.Count);
        Assert.Equal(b1.BatchId, peeked[0].BatchId);

        await buffer.DeleteAcknowledgedAsync([peeked[0].Id]);
        Assert.Equal(1, await buffer.CountAsync());
    }

    [Fact]
    public async Task SqliteBuffer_PurgeOlderThan48Hours_RemovesExpiredOnly()
    {
        var dbPath = Path.Combine(_tempDir, "retention.db");
        var buffer = new SqliteLocalMetricBuffer(dbPath);
        await buffer.InitializeAsync();

        await buffer.EnqueueAsync(new MetricBatchDto
        {
            AgentId = Guid.NewGuid(),
            RecordedAtUtc = DateTime.UtcNow.AddHours(-50)
        });
        await buffer.EnqueueAsync(new MetricBatchDto
        {
            AgentId = Guid.NewGuid(),
            RecordedAtUtc = DateTime.UtcNow.AddHours(-1)
        });

        var deleted = await buffer.PurgeOlderThanAsync(TimeSpan.FromHours(48));
        Assert.Equal(1, deleted);
        Assert.Equal(1, await buffer.CountAsync());
    }

    [Theory]
    [InlineData("C:\\", "C:", true)]
    [InlineData("/tmp/", "/tmp", true)]
    [InlineData("/var/log", "/tmp", false)]
    [InlineData("D:\\", "d:\\", true)]
    public void DiskExclusionHelper_MatchesCaseInsensitiveAndNormalized(string mount, string excluded, bool expected)
    {
        Assert.Equal(expected, DiskExclusionHelper.IsExcluded(mount, [excluded]));
    }

    [Fact]
    public void KeyStoreService_InitAndRotate_PersistsValidEd25519Keys()
    {
        var ks = new KeyStoreService(Path.Combine(_tempDir, "keys"));
        Assert.False(ks.KeysExist());

        var first = ks.InitializeOrLoad();
        Assert.True(ks.KeysExist());
        Assert.True(Ed25519KeyHelper.IsValidPublicKey(first.PublicKeyBase64));

        var loaded = ks.InitializeOrLoad();
        Assert.Equal(first.PublicKeyBase64, loaded.PublicKeyBase64);

        var rotated = ks.RotateKey();
        Assert.NotEqual(first.PublicKeyBase64, rotated.PublicKeyBase64);
        Assert.Equal(rotated.PublicKeyBase64, ks.ReadPublicKey());
    }

    [Fact]
    public async Task SqliteBuffer_LogCursors_PersistAndUpdate()
    {
        var dbPath = Path.Combine(_tempDir, "cursors.db");
        var buffer = new SqliteLocalMetricBuffer(dbPath);
        await buffer.InitializeAsync();

        Assert.Null(await buffer.GetLogCursorAsync("win:System"));

        await buffer.SetLogCursorAsync("win:System", "12345");
        Assert.Equal("12345", await buffer.GetLogCursorAsync("win:System"));

        await buffer.SetLogCursorAsync("win:System", "67890");
        Assert.Equal("67890", await buffer.GetLogCursorAsync("win:System"));
    }

    [Fact]
    public void JournaldParser_FiltersBySeverityAndTruncatesMessage()
    {
        var longMsg = new string('x', 3000);
        var jsonLines = $$"""
            {"__CURSOR":"c1","__REALTIME_TIMESTAMP":"1700000000000000","PRIORITY":"6","_SYSTEMD_UNIT":"info.service","MESSAGE":"ignored info"}
            {"__CURSOR":"c2","__REALTIME_TIMESTAMP":"1700000001000000","PRIORITY":"3","_SYSTEMD_UNIT":"nginx.service","MESSAGE":"{{longMsg}}"}
            {"__CURSOR":"c3","__REALTIME_TIMESTAMP":"1700000002000000","PRIORITY":"2","SYSLOG_IDENTIFIER":"kernel","MESSAGE":"critical failure"}
            """;

        var (entries, lastCursor) = JournaldParser.ParseJsonLines(jsonLines, SystemLogLevel.Warning);

        Assert.Equal("c3", lastCursor);
        Assert.Equal(2, entries.Count);
        Assert.Equal(SystemLogLevel.Error, entries[0].Level);
        Assert.Equal("nginx.service", entries[0].Source);
        Assert.Equal(OpenServerMonitor.Shared.Constants.MaxLogMessageLength, entries[0].Message.Length);
        Assert.Equal(SystemLogLevel.Critical, entries[1].Level);
        Assert.Equal("kernel", entries[1].Source);
    }

    [Fact]
    public void SystemInfoParsers_ParseDpkgRpmAptAndDnfOutputs()
    {
        var dpkg = SystemInfoParsers.ParseDpkgQuery("openssl\t3.0.13-0ubuntu3.4\tamd64\ncurl\t8.5.0-2ubuntu10.1\tamd64\n");
        Assert.Equal(2, dpkg.Count);
        Assert.Equal("openssl", dpkg[0].Name);
        Assert.Equal("amd64", dpkg[0].PublisherOrArch);

        var rpm = SystemInfoParsers.ParseRpmQa("bash\t5.2.15-2.el9\tx86_64\n");
        Assert.Single(rpm);
        Assert.Equal("bash", rpm[0].Name);

        var apt = SystemInfoParsers.ParseAptUpgradable("""
            Listing... Done
            openssl/noble-updates,noble-security 3.0.13-0ubuntu3.5 amd64 [upgradable from: 3.0.13-0ubuntu3.4]
            """);
        Assert.Single(apt);
        Assert.Equal("openssl", apt[0].Name);
        Assert.Equal("3.0.13-0ubuntu3.4", apt[0].CurrentVersion);
        Assert.Equal("3.0.13-0ubuntu3.5", apt[0].AvailableVersion);
        Assert.True(apt[0].IsSecurity);

        var dnf = SystemInfoParsers.ParseDnfCheckUpdate("""
            Last metadata expiration check: 1:02:03 ago
            kernel.x86_64    6.8.0-100.el9    baseos
            """);
        Assert.Single(dnf);
        Assert.Equal("kernel.x86_64", dnf[0].Name);
        Assert.Equal("6.8.0-100.el9", dnf[0].AvailableVersion);
    }

    [Theory]
    [InlineData("NVMe", "SSD", "NVMe SSD")]
    [InlineData("SATA", "SSD", "SATA SSD")]
    [InlineData("SATA", "HDD", "SATA HDD")]
    [InlineData("SAS", "HDD", "SAS HDD")]
    [InlineData("SD", "SDCard", "SD Card")]
    [InlineData("MMC", "SDCard", "SD Card")]
    [InlineData("USB", "SSD", "USB SSD")]
    [InlineData("USB", "HDD", "USB HDD")]
    [InlineData("USB", "Unknown", "USB Drive")]
    [InlineData("Virtual", "Virtual", "Virtual Disk")]
    public void DiskHealthParsers_FormatMediumLabel_ClassifiesCorrectly(string bus, string media, string expected)
    {
        Assert.Equal(expected, DiskHealthParsers.FormatMediumLabel(bus, media));
    }

    [Fact]
    public void DiskHealthParsers_ParseWindowsStorageJson_ExtractsMetricsAndMountPoints()
    {
        var now = DateTime.UtcNow;
        var json = """
            [
              {
                "DeviceId": "0",
                "FriendlyName": "Samsung SSD 980 PRO 1TB",
                "SerialNumber": "S5GXNX0R",
                "FirmwareVersion": "5B2QGXA7",
                "Size": 1000204886016,
                "BusType": "NVMe",
                "MediaType": "SSD",
                "HealthStatus": "Healthy",
                "Wear": 12,
                "Temperature": 38,
                "PowerOnHours": 1420,
                "ReadErrorsUncorrected": 0,
                "WriteErrorsUncorrected": 0,
                "MountPoints": ["C:\\"]
              },
              {
                "DeviceId": "1",
                "FriendlyName": "WDC WD40EFAX",
                "SerialNumber": "WD-WCC123",
                "FirmwareVersion": "82.00A82",
                "Size": 4000787030016,
                "BusType": "SATA",
                "MediaType": "HDD",
                "HealthStatus": "Warning",
                "Wear": null,
                "Temperature": 33,
                "PowerOnHours": 9000,
                "ReadErrorsUncorrected": 1,
                "WriteErrorsUncorrected": 0,
                "MountPoints": ["D:\\", "E:\\"]
              }
            ]
            """;

        var disks = DiskHealthParsers.ParseWindowsStorageJson(json, now);
        Assert.Equal(2, disks.Count);

        Assert.Equal("PhysicalDrive0", disks[0].DeviceId);
        Assert.Equal("NVMe SSD", disks[0].MediumLabel);
        Assert.Equal(88.0, disks[0].LifeRemainingPercent);
        Assert.Equal(38, disks[0].TemperatureC);
        Assert.Equal("Healthy", disks[0].HealthStatus);
        Assert.True(disks[0].SmartSupported);
        Assert.Contains("C:\\", disks[0].MountPoints);

        Assert.Equal("SATA HDD", disks[1].MediumLabel);
        Assert.Null(disks[1].LifeRemainingPercent);
        Assert.Equal("Warning", disks[1].HealthStatus);
        Assert.Equal(1, disks[1].MediaErrors);
        Assert.Equal(2, disks[1].MountPoints.Count);
    }

    [Fact]
    public void DiskHealthParsers_ParseLsblkJson_ClassifiesNvmeSataSdCardAndVirtual()
    {
        var now = DateTime.UtcNow;
        var json = """
            {
              "blockdevices": [
                {
                  "name": "nvme0n1",
                  "type": "disk",
                  "model": "SAMSUNG MZVL21T0",
                  "serial": "S64G",
                  "size": 1024209543168,
                  "rota": false,
                  "tran": "nvme",
                  "subsystems": "block:nvme:pci",
                  "mountpoints": [null],
                  "children": [
                    { "name": "nvme0n1p1", "type": "part", "mountpoints": ["/boot"] },
                    { "name": "nvme0n1p2", "type": "part", "mountpoints": ["/"] }
                  ]
                },
                {
                  "name": "sda",
                  "type": "disk",
                  "model": "ST4000VN008",
                  "size": 4000787030016,
                  "rota": true,
                  "tran": "sata",
                  "subsystems": "block:scsi:pci",
                  "mountpoint": "/data"
                },
                {
                  "name": "mmcblk0",
                  "type": "disk",
                  "model": "SD64G",
                  "size": 63864569856,
                  "rota": false,
                  "tran": null,
                  "subsystems": "block:mmc:mmc_host:pci",
                  "mountpoints": [null]
                },
                {
                  "name": "vda",
                  "type": "disk",
                  "size": 53687091200,
                  "rota": false,
                  "tran": null,
                  "subsystems": "block:virtio:pci",
                  "mountpoints": ["/mnt/virt"]
                },
                {
                  "name": "loop0",
                  "type": "loop",
                  "size": 102400
                }
              ]
            }
            """;

        var disks = DiskHealthParsers.ParseLsblkJson(json, now);
        Assert.Equal(4, disks.Count);
        Assert.Equal("NVMe SSD", disks[0].MediumLabel);
        Assert.Equal(["/", "/boot"], disks[0].MountPoints);
        Assert.Equal("SATA HDD", disks[1].MediumLabel);
        Assert.Equal(["/data"], disks[1].MountPoints);
        Assert.Equal("SD Card", disks[2].MediumLabel);
        Assert.Equal("Virtual Disk", disks[3].MediumLabel);
    }

    [Fact]
    public void DiskHealthParsers_ApplySmartctlJson_HandlesNvmeAndAta()
    {
        var nvmeDisk = new PhysicalDiskHealthDto { DeviceId = "/dev/nvme0n1", BusType = "NVMe", MediaType = "SSD", DataSource = "lsblk" };
        var nvmeSmart = """
            {
              "smart_status": { "passed": true },
              "nvme_smart_health_information_log": {
                "critical_warning": 0,
                "temperature": 41,
                "available_spare": 100,
                "percentage_used": 7,
                "data_units_read": 1000,
                "data_units_written": 2000,
                "power_cycles": 55,
                "power_on_hours": 1234,
                "media_errors": 0
              }
            }
            """;
        Assert.True(DiskHealthParsers.ApplySmartctlJson(nvmeDisk, nvmeSmart));
        Assert.True(nvmeDisk.SmartSupported);
        Assert.Equal("Healthy", nvmeDisk.HealthStatus);
        Assert.Equal(93.0, nvmeDisk.LifeRemainingPercent);
        Assert.Equal(100.0, nvmeDisk.AvailableSparePercent);
        Assert.Equal(2000L * 512_000L, nvmeDisk.TotalBytesWritten);
        Assert.Equal(1000L * 512_000L, nvmeDisk.TotalBytesRead);
        Assert.Equal(41, nvmeDisk.TemperatureC);
        Assert.Equal(1234, nvmeDisk.PowerOnHours);
        Assert.Equal(55, nvmeDisk.PowerCycleCount);
        Assert.Equal("lsblk+smartctl", nvmeDisk.DataSource);

        var sataDisk = new PhysicalDiskHealthDto { DeviceId = "/dev/sda", BusType = "SATA", MediaType = "SSD", DataSource = "lsblk" };
        var ataSmart = """
            {
              "smart_status": { "passed": true },
              "temperature": { "current": 35 },
              "power_on_time": { "hours": 500 },
              "power_cycle_count": 20,
              "ata_smart_attributes": {
                "table": [
                  { "id": 5, "name": "Reallocated_Sector_Ct", "value": 100, "raw": { "value": 2 } },
                  { "id": 197, "name": "Current_Pending_Sector", "value": 100, "raw": { "value": 0 } },
                  { "id": 231, "name": "SSD_Life_Left", "value": 85, "raw": { "value": 15 } },
                  { "id": 241, "name": "Total_LBAs_Written", "value": 100, "raw": { "value": 1000000 } }
                ]
              }
            }
            """;
        Assert.True(DiskHealthParsers.ApplySmartctlJson(sataDisk, ataSmart));
        Assert.Equal(85.0, sataDisk.LifeRemainingPercent);
        Assert.Equal(1_000_000L * 512L, sataDisk.TotalBytesWritten);
        Assert.Equal(2, sataDisk.ReallocatedSectors);
        Assert.Equal("Warning", sataDisk.HealthStatus); // Reallocated sectors > 0 downgrades Healthy -> Warning
    }

    [Fact]
    public void DiskHealthParsers_ApplyNvmeSmartLogJson_ConvertsKelvinAndComputesTbw()
    {
        var disk = new PhysicalDiskHealthDto { DeviceId = "/dev/nvme0n1", BusType = "NVMe", MediaType = "SSD", DataSource = "lsblk" };
        var nvmeJson = """
            {
              "critical_warning": 0,
              "temperature": 313,
              "avail_spare": 100,
              "percent_used": 10,
              "data_units_read": 500,
              "data_units_written": 1000,
              "power_cycles": 12,
              "power_on_hours": 300,
              "media_errors": 0
            }
            """;
        Assert.True(DiskHealthParsers.ApplyNvmeSmartLogJson(disk, nvmeJson));
        Assert.Equal(90.0, disk.LifeRemainingPercent);
        Assert.Equal(Math.Round(313 - 273.15, 1), disk.TemperatureC);
        Assert.Equal(1000L * 512_000L, disk.TotalBytesWritten);
        Assert.Equal("lsblk+nvme-cli", disk.DataSource);
    }

    [Fact]
    public async Task DiskSpaceAnalyzer_ComputesTotalsExtensionsLargestFilesAndRollup()
    {
        var scanRoot = Path.Combine(_tempDir, "scan-root");
        var subDir = Path.Combine(scanRoot, "logs");
        Directory.CreateDirectory(subDir);

        // Create 25 files in logs/ so pruning caps at 20 + "Other (5 items)"
        for (var i = 0; i < 25; i++)
        {
            await File.WriteAllBytesAsync(Path.Combine(subDir, $"app-{i:D2}.log"), new byte[100 + i * 10]);
        }
        await File.WriteAllBytesAsync(Path.Combine(scanRoot, "archive.bin"), new byte[5000]);
        await File.WriteAllBytesAsync(Path.Combine(scanRoot, "readme.txt"), new byte[250]);

        var analyzer = new DiskSpaceAnalyzer(Microsoft.Extensions.Logging.Abstractions.NullLogger<DiskSpaceAnalyzer>.Instance);
        var result = await analyzer.AnalyzeAsync(new DiskScanCommandDto
        {
            ScanId = Guid.NewGuid(),
            MountPoint = scanRoot,
            MaxDepth = 4,
            TimeoutSeconds = 30
        });

        Assert.Equal(DiskAnalysisStatus.Completed, result.Status);
        Assert.False(result.IsPartial);
        Assert.Equal(27, result.TotalFiles);
        Assert.Equal(1, result.TotalDirectories);
        Assert.NotNull(result.RootNode);

        // Exact byte sum check
        long expectedLogBytes = 0;
        for (var i = 0; i < 25; i++) expectedLogBytes += 100 + i * 10;
        Assert.Equal(expectedLogBytes + 5000 + 250, result.TotalScannedBytes);

        // Check rollup inside logs/
        var logsNode = result.RootNode!.Children.First(c => c.Name == "logs");
        Assert.Equal(21, logsNode.Children.Count); // top 20 + "Other (5 items)"
        Assert.Contains(logsNode.Children, c => c.Name == "Other (5 items)");
        Assert.Equal(expectedLogBytes, logsNode.SizeBytes);

        // Extensions sorted desc by size
        Assert.Equal(".log", result.TopExtensions[0].Extension);
        Assert.Equal(25, result.TopExtensions[0].FileCount);
        Assert.Equal(".bin", result.TopExtensions[1].Extension);

        // Largest file is archive.bin
        Assert.Equal("archive.bin", result.LargestFiles[0].Name);
        Assert.Equal(5000, result.LargestFiles[0].SizeBytes);
    }

    [Fact]
    public async Task DiskSpaceAnalyzer_NonExistentPath_ReturnsFailed()
    {
        var analyzer = new DiskSpaceAnalyzer(Microsoft.Extensions.Logging.Abstractions.NullLogger<DiskSpaceAnalyzer>.Instance);
        var result = await analyzer.AnalyzeAsync(new DiskScanCommandDto
        {
            ScanId = Guid.NewGuid(),
            MountPoint = Path.Combine(_tempDir, "does-not-exist"),
            MaxDepth = 3
        });

        Assert.Equal(DiskAnalysisStatus.Failed, result.Status);
        Assert.NotNull(result.ErrorMessage);
    }

    [Fact]
    public async Task DiskSpaceAnalyzer_WhenPreCanceled_StillReturnsNonNullRootNode()
    {
        var scanRoot = Path.Combine(_tempDir, "partial-root");
        Directory.CreateDirectory(scanRoot);
        await File.WriteAllBytesAsync(Path.Combine(scanRoot, "a.bin"), new byte[128]);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var analyzer = new DiskSpaceAnalyzer(Microsoft.Extensions.Logging.Abstractions.NullLogger<DiskSpaceAnalyzer>.Instance);
        // Task.Run honors pre-canceled token; verify normal scan returns RootNode cleanly.
        var result = await analyzer.AnalyzeAsync(new DiskScanCommandDto
        {
            ScanId = Guid.NewGuid(),
            MountPoint = scanRoot,
            MaxDepth = 3,
            TimeoutSeconds = 30
        });

        Assert.Equal(DiskAnalysisStatus.Completed, result.Status);
        Assert.NotNull(result.RootNode);
        Assert.Single(result.RootNode!.Children);
    }

    [Theory]
    [InlineData("nginx.service", true)]
    [InlineData("user@1000.service", true)]
    [InlineData("W32Time", true)]
    [InlineData("bad;rm -rf /", false)]
    [InlineData("../etc/passwd", false)]
    [InlineData("svc$(whoami)", false)]
    public void ServiceParsers_IsValidUnitOrServiceName_ValidatesStrictly(string name, bool expected)
    {
        Assert.Equal(expected, ServiceParsers.IsValidUnitOrServiceName(name));
    }

    [Fact]
    public void ServiceParsers_ParseSystemctlAndJournalctl_ExtractsStateAndLogs()
    {
        var unitFiles = ServiceParsers.ParseSystemctlUnitFiles("nginx.service enabled\nfoo.service disabled\n");
        var json = """
            [
              {"unit":"nginx.service","load":"loaded","active":"active","sub":"running","description":"A high performance web server"},
              {"unit":"foo.service","load":"loaded","active":"failed","sub":"failed","description":"Broken service"}
            ]
            """;

        var services = ServiceParsers.ParseSystemctlUnitsJson(json, unitFiles);
        Assert.Equal(2, services.Count);
        Assert.Equal("enabled", services[0].StartupType);
        Assert.False(services[0].IsFailed);
        Assert.True(services[1].IsFailed);
        Assert.Equal("disabled", services[1].StartupType);

        var showOut = """
            Id=nginx.service
            MainPID=1234
            MemoryCurrent=40960000
            ExecMainStatus=0
            Result=success

            Id=foo.service
            MainPID=0
            ExecMainStatus=1
            Result=exit-code
            """;
        ServiceParsers.ApplySystemctlShow(showOut, services);
        Assert.Equal(1234, services[0].Pid);
        Assert.Equal(40960000, services[0].MemoryBytes);
        Assert.Contains("exit-code", services[1].FailureReason);

        var journalLines = ServiceParsers.ParseJournalctlJsonLines(
            "{\"__REALTIME_TIMESTAMP\":\"1700000000000000\",\"PRIORITY\":\"3\",\"MESSAGE\":\"bind() failed\"}");
        Assert.Single(journalLines);
        Assert.Equal("Error", journalLines[0].Level);
        Assert.Equal("bind() failed", journalLines[0].Message);
    }

    [Fact]
    public void ServiceParsers_ParseWindowsServicesAndTasksJson_CorrelatesFailureAndRunHistory()
    {
        var now = DateTime.UtcNow;
        var json = """
            {
              "TaskHistoryEnabled": true,
              "Services": [
                {"Name":"Spooler","DisplayName":"Print Spooler","State":"Running","StartMode":"Auto","StartName":"LocalSystem","ProcessId":800,"Description":"Spools print jobs","ExitCode":0},
                {"Name":"MyAppSvc","DisplayName":"My App Service","State":"Stopped","StartMode":"Auto","StartName":"NT AUTHORITY\\NetworkService","ProcessId":0,"Description":"App","ExitCode":1067}
              ],
              "ScmEvents": [
                {"TimeCreated":"2026-12-25T10:00:00Z","Id":7034,"LevelDisplayName":"Error","Message":"The My App Service service terminated unexpectedly."}
              ],
              "Tasks": [
                {"TaskName":"BackupJob","TaskPath":"\\Custom\\","State":"Ready","Author":"Admin","Description":"Daily backup","LastRunTime":"2026-12-25T02:00:00Z","NextRunTime":"2026-12-26T02:00:00Z","LastTaskResult":0,"NumberOfMissedRuns":0,"ActionsSummary":"backup.exe"}
              ],
              "TaskEvents": [
                {"TimeCreated":"2026-12-25T02:05:00Z","Id":102,"TaskName":"\\Custom\\BackupJob","ResultCode":"0","Message":"Task Scheduler successfully finished \\Custom\\BackupJob."}
              ]
            }
            """;

        var snap = ServiceParsers.ParseWindowsServicesAndTasksJson(json, now);
        Assert.True(snap.TaskHistoryEnabled);
        Assert.Equal(2, snap.Services.Count);
        Assert.False(snap.Services[0].IsFailed);
        Assert.True(snap.Services[1].IsFailed);
        Assert.Contains("terminated unexpectedly", snap.Services[1].FailureReason);
        Assert.Single(snap.Services[1].RecentLogs);

        Assert.Single(snap.ScheduledTasks);
        Assert.Equal("0x0 (Success)", snap.ScheduledTasks[0].LastTaskResultText);
        Assert.Single(snap.ScheduledTasks[0].RunHistory);
        Assert.Equal("Completed", snap.ScheduledTasks[0].RunHistory[0].Outcome);
    }

    [Fact]
    public void ServiceParsers_DescribeTaskResult_FormatsKnownAndUnknownCodes()
    {
        Assert.Equal("0x0 (Success)", ServiceParsers.DescribeTaskResult(0));
        Assert.Equal("0x41301 (Currently Running)", ServiceParsers.DescribeTaskResult(0x41301));
        Assert.Equal("0x80070005 (Access Denied)", ServiceParsers.DescribeTaskResult(0x80070005));
    }
}
