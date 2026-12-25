using ClosedXML.Excel;
using OpenServerMonitor.Data.Entities;
using OpenServerMonitor.Shared.Models;
using OpenServerMonitor.WebApi.Services;
using Xunit;

namespace OpenServerMonitor.WebApi.Tests;

public sealed class WebApiTests
{
    [Fact]
    public void PasswordGenerator_ProducesExpectedLength()
    {
        var pw1 = PasswordGenerator.GenerateSecureRandom(20);
        var pw2 = PasswordGenerator.GenerateSecureRandom(20);

        Assert.Equal(20, pw1.Length);
        Assert.Equal(20, pw2.Length);
        Assert.NotEqual(pw1, pw2);
    }

    [Theory]
    [InlineData("openservermonitor-agent_1.0.0_amd64.deb", true)]
    [InlineData("../secrets.txt", false)]
    [InlineData("sub/file.rpm", false)]
    [InlineData("..\\windows.exe", false)]
    [InlineData("", false)]
    public void InstallerCatalogHelper_PreventsPathTraversal(string fileName, bool expected)
    {
        Assert.Equal(expected, InstallerCatalogHelper.IsSafeFileName(fileName));
    }

    [Fact]
    public void ExcelExportService_CreatesValidMultiSheetWorkbook()
    {
        var agent = new Agent
        {
            Hostname = "web-01",
            DisplayName = "Web Server 01",
            OsType = OsPlatformType.Linux,
            OsVersion = "Ubuntu 24.04",
            Status = AgentStatus.Online
        };

        var now = DateTime.UtcNow;
        var bytes = ExcelExportService.BuildServerReportWorkbook(
            agent,
            now.AddHours(-1),
            now,
            [new CpuMetric { RecordedAtUtc = now, TotalPercent = 33.4, CoreCount = 4 }],
            [new MemoryMetric { RecordedAtUtc = now, TotalBytes = 8_000_000_000, UsedBytes = 4_000_000_000, UsedPercent = 50 }],
            [new DiskMetric { RecordedAtUtc = now, MountPoint = "/", Filesystem = "ext4", UsedPercent = 40 }],
            [new NetworkMetric { RecordedAtUtc = now, InterfaceName = "eth0", Status = "Up", RxBytesPerSec = 1024 }],
            [new ProcessMetric { RecordedAtUtc = now, Pid = 1, Name = "systemd", WorkingSetBytes = 12_000_000, PrivateBytes = 8_000_000 }],
            [new SessionMetric { RecordedAtUtc = now, SessionId = "1", Username = "admin", SessionType = "SSH", State = "Active" }]);

        using var ms = new MemoryStream(bytes);
        using var wb = new XLWorkbook(ms);

        Assert.Equal(7, wb.Worksheets.Count);
        Assert.True(wb.Worksheets.Contains("Summary"));
        Assert.True(wb.Worksheets.Contains("CPU"));
        Assert.True(wb.Worksheets.Contains("Memory"));
        Assert.True(wb.Worksheets.Contains("Disks"));
        Assert.True(wb.Worksheets.Contains("Network"));
        Assert.True(wb.Worksheets.Contains("Processes"));
        Assert.True(wb.Worksheets.Contains("Sessions"));
    }

    [Fact]
    public void ExcelExportService_BuildSystemLogsWorkbook_ContainsFilteredRows()
    {
        var agent = new Agent { Hostname = "srv-01", DisplayName = "Server 01" };
        var now = DateTime.UtcNow;
        var logs = new List<SystemLogEntry>
        {
            new() { RecordedAtUtc = now, Channel = "System", Source = "Service Control Manager", EventId = 7034, Level = 2, Message = "Service crashed." },
            new() { RecordedAtUtc = now.AddMinutes(-1), Channel = "journald", Source = "sshd.service", EventId = 0, Level = 3, Message = "Failed password" }
        };

        var bytes = ExcelExportService.BuildSystemLogsWorkbook(agent, now.AddHours(-1), now, logs);
        using var ms = new MemoryStream(bytes);
        using var wb = new XLWorkbook(ms);

        Assert.True(wb.Worksheets.Contains("SystemLogs"));
        var ws = wb.Worksheet("SystemLogs");
        Assert.Equal("Error", ws.Cell(5, 2).GetString());
        Assert.Equal("Service crashed.", ws.Cell(5, 6).GetString());
        Assert.Equal("Warning", ws.Cell(6, 2).GetString());
    }

    [Fact]
    public void ExcelExportService_BuildSystemInfoWorkbook_ContainsAllFourSheets()
    {
        var agent = new Agent { Hostname = "srv-01", DisplayName = "Server 01" };
        var info = new SystemInfoDto
        {
            CpuModel = "AMD EPYC 7R13",
            LogicalCores = 8,
            OsName = "Ubuntu 24.04",
            OsVersion = "24.04",
            KernelVersion = "6.8.0-45-generic",
            PackageManager = "dpkg/apt",
            InstalledPackages = [new InstalledPackageDto { Name = "nginx", Version = "1.24.0", PublisherOrArch = "amd64" }],
            PendingUpdates = [new PendingUpdateDto { Name = "openssl", CurrentVersion = "3.0.1", AvailableVersion = "3.0.2", IsSecurity = true }],
            DeployedUpdates = [new DeployedUpdateDto { HotFixId = "KB5034441", Description = "Security Update", InstalledOn = "2026-12-01" }]
        };

        var bytes = ExcelExportService.BuildSystemInfoWorkbook(agent, info);
        using var ms = new MemoryStream(bytes);
        using var wb = new XLWorkbook(ms);

        Assert.Equal(4, wb.Worksheets.Count);
        Assert.True(wb.Worksheets.Contains("Summary"));
        Assert.True(wb.Worksheets.Contains("InstalledPackages"));
        Assert.True(wb.Worksheets.Contains("PendingUpdates"));
        Assert.True(wb.Worksheets.Contains("DeployedUpdates"));
        Assert.Equal("nginx", wb.Worksheet("InstalledPackages").Cell(2, 1).GetString());
        Assert.Equal("Yes", wb.Worksheet("PendingUpdates").Cell(2, 5).GetString());
    }

    [Fact]
    public void ExcelExportService_IncludesDiskHealthSheet_WhenProvided()
    {
        var agent = new Agent { Hostname = "srv-01", DisplayName = "Server 01" };
        var now = DateTime.UtcNow;
        var diskHealth = new List<PhysicalDiskHealthDto>
        {
            new()
            {
                DeviceId = "/dev/nvme0n1",
                Model = "Samsung 980 PRO",
                BusType = "NVMe",
                MediaType = "SSD",
                MediumLabel = "NVMe SSD",
                SizeBytes = 1_000_204_886_016,
                MountPoints = ["/"],
                SmartSupported = true,
                HealthStatus = "Healthy",
                LifeRemainingPercent = 94.5,
                TemperatureC = 39,
                TotalBytesWritten = 10_737_418_240_000,
                TotalBytesRead = 21_474_836_480_000,
                PowerOnHours = 1200,
                DataSource = "lsblk+smartctl",
                CollectedAtUtc = now
            }
        };

        var bytes = ExcelExportService.BuildServerReportWorkbook(
            agent, now.AddHours(-1), now, [], [], [], [], [], [], diskHealth);

        using var ms = new MemoryStream(bytes);
        using var wb = new XLWorkbook(ms);

        Assert.Equal(8, wb.Worksheets.Count);
        Assert.True(wb.Worksheets.Contains("DiskHealth"));
        var ws = wb.Worksheet("DiskHealth");
        Assert.Equal("NVMe SSD", ws.Cell(2, 3).GetString());
        Assert.Equal("Healthy", ws.Cell(2, 7).GetString());
        Assert.Equal(94.5, ws.Cell(2, 8).GetDouble());
    }

    [Fact]
    public void ExcelExportService_BuildDiskAnalysisWorkbook_ContainsAllFourSheets()
    {
        var agent = new Agent { Hostname = "srv-01", DisplayName = "Server 01" };
        var now = DateTime.UtcNow;
        var analysis = new DiskAnalysisResultDto
        {
            ScanId = Guid.NewGuid(),
            MountPoint = "C:\\",
            Status = DiskAnalysisStatus.Completed,
            TotalScannedBytes = 10_000_000,
            TotalFiles = 12,
            TotalDirectories = 3,
            DurationMs = 1500,
            CompletedAtUtc = now,
            RootNode = new StorageNodeDto
            {
                Name = "C:\\",
                Path = "C:\\",
                SizeBytes = 10_000_000,
                FileCount = 12,
                IsDirectory = true,
                Children =
                [
                    new StorageNodeDto { Name = "Windows", Path = "C:\\Windows", SizeBytes = 8_000_000, FileCount = 10, IsDirectory = true }
                ]
            },
            TopExtensions = [new ExtensionStatDto { Extension = ".dll", TotalBytes = 7_000_000, FileCount = 9, PercentOfScanned = 70 }],
            LargestFiles = [new LargestFileDto { Name = "pagefile.sys", FullPath = "C:\\pagefile.sys", Extension = ".sys", SizeBytes = 2_000_000, LastModifiedUtc = now }]
        };

        var bytes = ExcelExportService.BuildDiskAnalysisWorkbook(agent, analysis);
        using var ms = new MemoryStream(bytes);
        using var wb = new XLWorkbook(ms);

        Assert.Equal(4, wb.Worksheets.Count);
        Assert.True(wb.Worksheets.Contains("Summary"));
        Assert.True(wb.Worksheets.Contains("TopFolders"));
        Assert.True(wb.Worksheets.Contains("FileTypes"));
        Assert.True(wb.Worksheets.Contains("LargestFiles"));
        Assert.Equal(".dll", wb.Worksheet("FileTypes").Cell(2, 1).GetString());
        Assert.Equal("pagefile.sys", wb.Worksheet("LargestFiles").Cell(2, 1).GetString());
    }

    [Fact]
    public void ExcelExportService_BuildServicesWorkbook_ContainsServicesTasksAndHistorySheets()
    {
        var agent = new Agent { Hostname = "win-01", DisplayName = "Windows 01" };
        var now = DateTime.UtcNow;
        var snap = new ServicesSnapshotDto
        {
            OsType = OsPlatformType.Windows,
            CollectedAtUtc = now,
            Services =
            [
                new ServiceItemDto { Name = "MySvc", DisplayName = "My Service", Status = "Stopped", StartupType = "Auto", ExitCode = 1067, IsFailed = true, FailureReason = "Crashed" }
            ],
            ScheduledTasks =
            [
                new ScheduledTaskDto
                {
                    Name = "NightlyBackup",
                    Path = "\\Ops\\",
                    State = "Ready",
                    LastTaskResult = 0,
                    LastTaskResultText = "0x0 (Success)",
                    RunHistory = [new ScheduledTaskRunDto { TimestampUtc = now, EventId = 102, Outcome = "Completed", ResultCode = "0", Message = "Done" }]
                }
            ]
        };

        var bytes = ExcelExportService.BuildServicesWorkbook(agent, snap);
        using var ms = new MemoryStream(bytes);
        using var wb = new XLWorkbook(ms);

        Assert.Equal(3, wb.Worksheets.Count);
        Assert.True(wb.Worksheets.Contains("Services"));
        Assert.True(wb.Worksheets.Contains("ScheduledTasks"));
        Assert.True(wb.Worksheets.Contains("TaskRunHistory"));
        Assert.Equal("Crashed", wb.Worksheet("Services").Cell(2, 11).GetString());
        Assert.Equal("NightlyBackup", wb.Worksheet("ScheduledTasks").Cell(2, 1).GetString());
        Assert.Equal("Completed", wb.Worksheet("TaskRunHistory").Cell(2, 5).GetString());
    }
}
