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
}
