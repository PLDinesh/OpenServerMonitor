using ClosedXML.Excel;
using OpenServerMonitor.Data.Entities;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.WebApi.Services;

public static class ExcelExportService
{
    public static byte[] BuildServerReportWorkbook(
        Agent agent,
        DateTime fromUtc,
        DateTime toUtc,
        IReadOnlyList<CpuMetric> cpu,
        IReadOnlyList<MemoryMetric> memory,
        IReadOnlyList<DiskMetric> disks,
        IReadOnlyList<NetworkMetric> network,
        IReadOnlyList<ProcessMetric> processes,
        IReadOnlyList<SessionMetric> sessions,
        IReadOnlyList<PhysicalDiskHealthDto>? diskHealth = null)
    {
        using var wb = new XLWorkbook();

        // Summary sheet
        var summary = wb.Worksheets.Add("Summary");
        summary.Cell(1, 1).Value = "OpenServerMonitor Report";
        summary.Cell(1, 1).Style.Font.Bold = true;
        summary.Cell(3, 1).Value = "Display Name"; summary.Cell(3, 2).Value = agent.DisplayName;
        summary.Cell(4, 1).Value = "Hostname"; summary.Cell(4, 2).Value = agent.Hostname;
        summary.Cell(5, 1).Value = "OS"; summary.Cell(5, 2).Value = $"{agent.OsType} {agent.OsVersion}";
        summary.Cell(6, 1).Value = "Architecture"; summary.Cell(6, 2).Value = agent.Architecture ?? "";
        summary.Cell(7, 1).Value = "Status"; summary.Cell(7, 2).Value = agent.Status.ToString();
        summary.Cell(8, 1).Value = "From (UTC)"; summary.Cell(8, 2).Value = fromUtc.ToString("u");
        summary.Cell(9, 1).Value = "To (UTC)"; summary.Cell(9, 2).Value = toUtc.ToString("u");
        summary.Cell(10, 1).Value = "Last Seen (UTC)"; summary.Cell(10, 2).Value = agent.LastSeenUtc?.ToString("u") ?? "Never";
        summary.Columns().AdjustToContents();

        // CPU sheet
        var wsCpu = wb.Worksheets.Add("CPU");
        WriteHeaders(wsCpu, "RecordedAtUtc", "Total%", "User%", "System%", "IoWait%", "Idle%", "Cores", "Load1m", "Load5m", "Load15m");
        for (var i = 0; i < cpu.Count; i++)
        {
            var r = i + 2;
            var c = cpu[i];
            wsCpu.Cell(r, 1).Value = c.RecordedAtUtc.ToString("u");
            wsCpu.Cell(r, 2).Value = c.TotalPercent;
            wsCpu.Cell(r, 3).Value = c.UserPercent;
            wsCpu.Cell(r, 4).Value = c.SystemPercent;
            wsCpu.Cell(r, 5).Value = c.IoWaitPercent;
            wsCpu.Cell(r, 6).Value = c.IdlePercent;
            wsCpu.Cell(r, 7).Value = c.CoreCount;
            wsCpu.Cell(r, 8).Value = c.LoadAverage1m ?? 0;
            wsCpu.Cell(r, 9).Value = c.LoadAverage5m ?? 0;
            wsCpu.Cell(r, 10).Value = c.LoadAverage15m ?? 0;
        }
        wsCpu.Columns().AdjustToContents();

        // Memory sheet
        var wsMem = wb.Worksheets.Add("Memory");
        WriteHeaders(wsMem, "RecordedAtUtc", "Used%", "TotalBytes", "UsedBytes", "AvailableBytes", "CachedBytes", "SwapTotalBytes", "SwapUsedBytes", "SwapUsed%");
        for (var i = 0; i < memory.Count; i++)
        {
            var r = i + 2;
            var m = memory[i];
            wsMem.Cell(r, 1).Value = m.RecordedAtUtc.ToString("u");
            wsMem.Cell(r, 2).Value = m.UsedPercent;
            wsMem.Cell(r, 3).Value = m.TotalBytes;
            wsMem.Cell(r, 4).Value = m.UsedBytes;
            wsMem.Cell(r, 5).Value = m.AvailableBytes;
            wsMem.Cell(r, 6).Value = m.CachedBytes;
            wsMem.Cell(r, 7).Value = m.SwapTotalBytes;
            wsMem.Cell(r, 8).Value = m.SwapUsedBytes;
            wsMem.Cell(r, 9).Value = m.SwapUsedPercent;
        }
        wsMem.Columns().AdjustToContents();

        // Disks sheet
        var wsDisk = wb.Worksheets.Add("Disks");
        WriteHeaders(wsDisk, "RecordedAtUtc", "MountPoint", "Filesystem", "Used%", "TotalBytes", "UsedBytes", "FreeBytes", "ReadIOPS", "WriteIOPS");
        for (var i = 0; i < disks.Count; i++)
        {
            var r = i + 2;
            var d = disks[i];
            wsDisk.Cell(r, 1).Value = d.RecordedAtUtc.ToString("u");
            wsDisk.Cell(r, 2).Value = d.MountPoint;
            wsDisk.Cell(r, 3).Value = d.Filesystem;
            wsDisk.Cell(r, 4).Value = d.UsedPercent;
            wsDisk.Cell(r, 5).Value = d.TotalBytes;
            wsDisk.Cell(r, 6).Value = d.UsedBytes;
            wsDisk.Cell(r, 7).Value = d.FreeBytes;
            wsDisk.Cell(r, 8).Value = d.ReadIops;
            wsDisk.Cell(r, 9).Value = d.WriteIops;
        }
        wsDisk.Columns().AdjustToContents();

        // Network sheet
        var wsNet = wb.Worksheets.Add("Network");
        WriteHeaders(wsNet, "RecordedAtUtc", "Interface", "Status", "IPv4", "MAC", "SpeedMbps", "RxBytes/s", "TxBytes/s", "RxErrors", "TxErrors", "RxDrops", "TxDrops");
        for (var i = 0; i < network.Count; i++)
        {
            var r = i + 2;
            var n = network[i];
            wsNet.Cell(r, 1).Value = n.RecordedAtUtc.ToString("u");
            wsNet.Cell(r, 2).Value = n.InterfaceName;
            wsNet.Cell(r, 3).Value = n.Status;
            wsNet.Cell(r, 4).Value = n.Ipv4Addresses;
            wsNet.Cell(r, 5).Value = n.MacAddress;
            wsNet.Cell(r, 6).Value = n.LinkSpeedMbps;
            wsNet.Cell(r, 7).Value = n.RxBytesPerSec;
            wsNet.Cell(r, 8).Value = n.TxBytesPerSec;
            wsNet.Cell(r, 9).Value = n.RxErrors;
            wsNet.Cell(r, 10).Value = n.TxErrors;
            wsNet.Cell(r, 11).Value = n.RxDrops;
            wsNet.Cell(r, 12).Value = n.TxDrops;
        }
        wsNet.Columns().AdjustToContents();

        // Processes sheet
        var wsProc = wb.Worksheets.Add("Processes");
        WriteHeaders(wsProc, "RecordedAtUtc", "PID", "Name", "User", "State", "CPU%", "WorkingSetBytes", "PrivateBytes", "Threads");
        for (var i = 0; i < processes.Count; i++)
        {
            var r = i + 2;
            var p = processes[i];
            wsProc.Cell(r, 1).Value = p.RecordedAtUtc.ToString("u");
            wsProc.Cell(r, 2).Value = p.Pid;
            wsProc.Cell(r, 3).Value = p.Name;
            wsProc.Cell(r, 4).Value = p.Username;
            wsProc.Cell(r, 5).Value = p.State;
            wsProc.Cell(r, 6).Value = p.CpuPercent;
            wsProc.Cell(r, 7).Value = p.WorkingSetBytes;
            wsProc.Cell(r, 8).Value = p.PrivateBytes;
            wsProc.Cell(r, 9).Value = p.ThreadCount;
        }
        wsProc.Columns().AdjustToContents();

        // Sessions sheet
        var wsSess = wb.Worksheets.Add("Sessions");
        WriteHeaders(wsSess, "RecordedAtUtc", "SessionId", "Username", "Type", "ClientHost", "State");
        for (var i = 0; i < sessions.Count; i++)
        {
            var r = i + 2;
            var s = sessions[i];
            wsSess.Cell(r, 1).Value = s.RecordedAtUtc.ToString("u");
            wsSess.Cell(r, 2).Value = s.SessionId;
            wsSess.Cell(r, 3).Value = s.Username;
            wsSess.Cell(r, 4).Value = s.SessionType;
            wsSess.Cell(r, 5).Value = s.ClientHost;
            wsSess.Cell(r, 6).Value = s.State;
        }
        wsSess.Columns().AdjustToContents();

        if (diskHealth is { Count: > 0 })
        {
            var wsDh = wb.Worksheets.Add("DiskHealth");
            WriteHeaders(
                wsDh,
                "DeviceId", "Model", "MediumType", "BusType", "SizeGB", "MountPoints",
                "HealthStatus", "LifeRemaining%", "TemperatureC", "BytesWrittenGB",
                "BytesReadGB", "PowerOnHours", "PowerCycles", "ReallocatedSectors",
                "PendingSectors", "MediaErrors", "DataSource");
            for (var i = 0; i < diskHealth.Count; i++)
            {
                var r = i + 2;
                var d = diskHealth[i];
                wsDh.Cell(r, 1).Value = d.DeviceId;
                wsDh.Cell(r, 2).Value = d.Model;
                wsDh.Cell(r, 3).Value = d.MediumLabel;
                wsDh.Cell(r, 4).Value = d.BusType;
                wsDh.Cell(r, 5).Value = Math.Round(d.SizeBytes / 1_073_741_824.0, 2);
                wsDh.Cell(r, 6).Value = string.Join(", ", d.MountPoints);
                wsDh.Cell(r, 7).Value = d.HealthStatus;
                if (d.LifeRemainingPercent.HasValue) wsDh.Cell(r, 8).Value = d.LifeRemainingPercent.Value;
                if (d.TemperatureC.HasValue) wsDh.Cell(r, 9).Value = d.TemperatureC.Value;
                if (d.TotalBytesWritten.HasValue) wsDh.Cell(r, 10).Value = Math.Round(d.TotalBytesWritten.Value / 1_073_741_824.0, 2);
                if (d.TotalBytesRead.HasValue) wsDh.Cell(r, 11).Value = Math.Round(d.TotalBytesRead.Value / 1_073_741_824.0, 2);
                if (d.PowerOnHours.HasValue) wsDh.Cell(r, 12).Value = d.PowerOnHours.Value;
                if (d.PowerCycleCount.HasValue) wsDh.Cell(r, 13).Value = d.PowerCycleCount.Value;
                if (d.ReallocatedSectors.HasValue) wsDh.Cell(r, 14).Value = d.ReallocatedSectors.Value;
                if (d.PendingSectors.HasValue) wsDh.Cell(r, 15).Value = d.PendingSectors.Value;
                if (d.MediaErrors.HasValue) wsDh.Cell(r, 16).Value = d.MediaErrors.Value;
                wsDh.Cell(r, 17).Value = d.DataSource;
            }
            wsDh.Columns().AdjustToContents();
        }

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static byte[] BuildSystemLogsWorkbook(
        Agent agent,
        DateTime fromUtc,
        DateTime toUtc,
        IReadOnlyList<SystemLogEntry> logs)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("SystemLogs");
        ws.Cell(1, 1).Value = $"System Logs — {agent.DisplayName} ({agent.Hostname})";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(2, 1).Value = $"Window (UTC): {fromUtc:u} to {toUtc:u} | Count: {logs.Count}";

        var headers = new[] { "RecordedAtUtc", "Level", "Channel", "Source", "EventId", "Message" };
        for (var i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(4, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
        }

        for (var i = 0; i < logs.Count; i++)
        {
            var r = i + 5;
            var l = logs[i];
            var levelLabel = l.Level switch
            {
                1 => "Critical",
                2 => "Error",
                3 => "Warning",
                _ => "Information"
            };
            ws.Cell(r, 1).Value = l.RecordedAtUtc.ToString("u");
            ws.Cell(r, 2).Value = levelLabel;
            ws.Cell(r, 3).Value = l.Channel;
            ws.Cell(r, 4).Value = l.Source;
            ws.Cell(r, 5).Value = l.EventId;
            ws.Cell(r, 6).Value = l.Message;
        }

        ws.Columns(1, 5).AdjustToContents();
        ws.Column(6).Width = 90;
        ws.Column(6).Style.Alignment.WrapText = true;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static byte[] BuildSystemInfoWorkbook(Agent agent, SystemInfoDto info)
    {
        using var wb = new XLWorkbook();

        var summary = wb.Worksheets.Add("Summary");
        summary.Cell(1, 1).Value = $"System Inventory — {agent.DisplayName} ({agent.Hostname})";
        summary.Cell(1, 1).Style.Font.Bold = true;
        summary.Cell(3, 1).Value = "CPU Model"; summary.Cell(3, 2).Value = info.CpuModel;
        summary.Cell(4, 1).Value = "Cores (Physical / Logical)"; summary.Cell(4, 2).Value = $"{info.PhysicalCores} / {info.LogicalCores}";
        summary.Cell(5, 1).Value = "OS Name"; summary.Cell(5, 2).Value = info.OsName;
        summary.Cell(6, 1).Value = "OS Version / Build"; summary.Cell(6, 2).Value = info.OsVersion;
        summary.Cell(7, 1).Value = "Kernel Version"; summary.Cell(7, 2).Value = info.KernelVersion;
        summary.Cell(8, 1).Value = "Architecture"; summary.Cell(8, 2).Value = info.Architecture;
        summary.Cell(9, 1).Value = "Package Manager"; summary.Cell(9, 2).Value = info.PackageManager;
        summary.Cell(10, 1).Value = "Uptime (Seconds)"; summary.Cell(10, 2).Value = info.UptimeSeconds;
        summary.Cell(11, 1).Value = "Collected At (UTC)"; summary.Cell(11, 2).Value = info.CollectedAtUtc.ToString("u");
        summary.Columns().AdjustToContents();

        var wsPkg = wb.Worksheets.Add("InstalledPackages");
        WriteHeaders(wsPkg, "Name", "Version", "Publisher / Arch", "Install Date");
        for (var i = 0; i < info.InstalledPackages.Count; i++)
        {
            var r = i + 2;
            var p = info.InstalledPackages[i];
            wsPkg.Cell(r, 1).Value = p.Name;
            wsPkg.Cell(r, 2).Value = p.Version;
            wsPkg.Cell(r, 3).Value = p.PublisherOrArch;
            wsPkg.Cell(r, 4).Value = p.InstallDate;
        }
        wsPkg.Columns().AdjustToContents();

        var wsPending = wb.Worksheets.Add("PendingUpdates");
        WriteHeaders(wsPending, "Name", "Current Version", "Available Version", "Category / Repo", "Security");
        for (var i = 0; i < info.PendingUpdates.Count; i++)
        {
            var r = i + 2;
            var u = info.PendingUpdates[i];
            wsPending.Cell(r, 1).Value = u.Name;
            wsPending.Cell(r, 2).Value = u.CurrentVersion;
            wsPending.Cell(r, 3).Value = u.AvailableVersion;
            wsPending.Cell(r, 4).Value = u.CategoryOrRepo;
            wsPending.Cell(r, 5).Value = u.IsSecurity ? "Yes" : "No";
        }
        wsPending.Columns().AdjustToContents();

        var wsDeployed = wb.Worksheets.Add("DeployedUpdates");
        WriteHeaders(wsDeployed, "HotFix ID", "Description", "Installed On", "Installed By");
        for (var i = 0; i < info.DeployedUpdates.Count; i++)
        {
            var r = i + 2;
            var d = info.DeployedUpdates[i];
            wsDeployed.Cell(r, 1).Value = d.HotFixId;
            wsDeployed.Cell(r, 2).Value = d.Description;
            wsDeployed.Cell(r, 3).Value = d.InstalledOn;
            wsDeployed.Cell(r, 4).Value = d.InstalledBy;
        }
        wsDeployed.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static byte[] BuildDiskAnalysisWorkbook(Agent agent, DiskAnalysisResultDto analysis)
    {
        using var wb = new XLWorkbook();

        var summary = wb.Worksheets.Add("Summary");
        summary.Cell(1, 1).Value = $"Storage Space Analysis — {agent.DisplayName} ({agent.Hostname})";
        summary.Cell(1, 1).Style.Font.Bold = true;
        summary.Cell(3, 1).Value = "Mount Point"; summary.Cell(3, 2).Value = analysis.MountPoint;
        summary.Cell(4, 1).Value = "Status"; summary.Cell(4, 2).Value = analysis.Status.ToString();
        summary.Cell(5, 1).Value = "Total Scanned (GB)"; summary.Cell(5, 2).Value = Math.Round(analysis.TotalScannedBytes / 1_073_741_824.0, 2);
        summary.Cell(6, 1).Value = "Total Scanned (Bytes)"; summary.Cell(6, 2).Value = analysis.TotalScannedBytes;
        summary.Cell(7, 1).Value = "Total Files"; summary.Cell(7, 2).Value = analysis.TotalFiles;
        summary.Cell(8, 1).Value = "Total Directories"; summary.Cell(8, 2).Value = analysis.TotalDirectories;
        summary.Cell(9, 1).Value = "Skipped Directories"; summary.Cell(9, 2).Value = analysis.SkippedDirectories;
        summary.Cell(10, 1).Value = "Partial Result"; summary.Cell(10, 2).Value = analysis.IsPartial ? "Yes" : "No";
        summary.Cell(11, 1).Value = "Duration (ms)"; summary.Cell(11, 2).Value = analysis.DurationMs;
        summary.Cell(12, 1).Value = "Completed At (UTC)"; summary.Cell(12, 2).Value = analysis.CompletedAtUtc.ToString("u");
        summary.Columns().AdjustToContents();

        var wsFolders = wb.Worksheets.Add("TopFolders");
        WriteHeaders(wsFolders, "Depth", "Name", "Path", "Type", "SizeGB", "SizeBytes", "FileCount", "PercentOfScanned");
        var totalForPct = Math.Max(1L, analysis.TotalScannedBytes);
        var folderRow = 2;
        void WriteNode(StorageNodeDto node, int depth)
        {
            wsFolders.Cell(folderRow, 1).Value = depth;
            wsFolders.Cell(folderRow, 2).Value = node.Name;
            wsFolders.Cell(folderRow, 3).Value = node.Path;
            wsFolders.Cell(folderRow, 4).Value = node.IsDirectory ? "Folder" : "File";
            wsFolders.Cell(folderRow, 5).Value = Math.Round(node.SizeBytes / 1_073_741_824.0, 2);
            wsFolders.Cell(folderRow, 6).Value = node.SizeBytes;
            wsFolders.Cell(folderRow, 7).Value = node.FileCount;
            wsFolders.Cell(folderRow, 8).Value = Math.Round((double)node.SizeBytes / totalForPct * 100.0, 2);
            folderRow++;
            foreach (var child in node.Children)
                WriteNode(child, depth + 1);
        }
        if (analysis.RootNode is not null)
            WriteNode(analysis.RootNode, 0);
        wsFolders.Columns().AdjustToContents();

        var wsTypes = wb.Worksheets.Add("FileTypes");
        WriteHeaders(wsTypes, "Extension", "TotalGB", "TotalBytes", "FileCount", "PercentOfScanned");
        for (var i = 0; i < analysis.TopExtensions.Count; i++)
        {
            var r = i + 2;
            var e = analysis.TopExtensions[i];
            wsTypes.Cell(r, 1).Value = e.Extension;
            wsTypes.Cell(r, 2).Value = Math.Round(e.TotalBytes / 1_073_741_824.0, 2);
            wsTypes.Cell(r, 3).Value = e.TotalBytes;
            wsTypes.Cell(r, 4).Value = e.FileCount;
            wsTypes.Cell(r, 5).Value = e.PercentOfScanned;
        }
        wsTypes.Columns().AdjustToContents();

        var wsFiles = wb.Worksheets.Add("LargestFiles");
        WriteHeaders(wsFiles, "Name", "FullPath", "Extension", "SizeGB", "SizeBytes", "LastModifiedUtc");
        for (var i = 0; i < analysis.LargestFiles.Count; i++)
        {
            var r = i + 2;
            var f = analysis.LargestFiles[i];
            wsFiles.Cell(r, 1).Value = f.Name;
            wsFiles.Cell(r, 2).Value = f.FullPath;
            wsFiles.Cell(r, 3).Value = f.Extension;
            wsFiles.Cell(r, 4).Value = Math.Round(f.SizeBytes / 1_073_741_824.0, 2);
            wsFiles.Cell(r, 5).Value = f.SizeBytes;
            wsFiles.Cell(r, 6).Value = f.LastModifiedUtc.ToString("u");
        }
        wsFiles.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static byte[] BuildServicesWorkbook(Agent agent, ServicesSnapshotDto snapshot)
    {
        using var wb = new XLWorkbook();

        var wsSvc = wb.Worksheets.Add("Services");
        WriteHeaders(wsSvc, "Name", "DisplayName", "Status", "SubState", "StartupType", "Account", "PID", "MemoryMB", "ExitCode", "Failed", "FailureReason", "Description");
        for (var i = 0; i < snapshot.Services.Count; i++)
        {
            var r = i + 2;
            var s = snapshot.Services[i];
            wsSvc.Cell(r, 1).Value = s.Name;
            wsSvc.Cell(r, 2).Value = s.DisplayName;
            wsSvc.Cell(r, 3).Value = s.Status;
            wsSvc.Cell(r, 4).Value = s.SubState;
            wsSvc.Cell(r, 5).Value = s.StartupType;
            wsSvc.Cell(r, 6).Value = s.Account;
            if (s.Pid.HasValue) wsSvc.Cell(r, 7).Value = s.Pid.Value;
            if (s.MemoryBytes.HasValue) wsSvc.Cell(r, 8).Value = Math.Round(s.MemoryBytes.Value / 1_048_576.0, 2);
            if (s.ExitCode.HasValue) wsSvc.Cell(r, 9).Value = s.ExitCode.Value;
            wsSvc.Cell(r, 10).Value = s.IsFailed ? "Yes" : "No";
            wsSvc.Cell(r, 11).Value = s.FailureReason;
            wsSvc.Cell(r, 12).Value = s.Description;
        }
        wsSvc.Columns(1, 10).AdjustToContents();
        wsSvc.Column(11).Width = 55;
        wsSvc.Column(12).Width = 45;

        if (snapshot.ScheduledTasks.Count > 0)
        {
            var wsTasks = wb.Worksheets.Add("ScheduledTasks");
            WriteHeaders(wsTasks, "TaskName", "Path", "State", "LastRunUtc", "NextRunUtc", "LastResult", "MissedRuns", "Author", "Actions");
            for (var i = 0; i < snapshot.ScheduledTasks.Count; i++)
            {
                var r = i + 2;
                var t = snapshot.ScheduledTasks[i];
                wsTasks.Cell(r, 1).Value = t.Name;
                wsTasks.Cell(r, 2).Value = t.Path;
                wsTasks.Cell(r, 3).Value = t.State;
                wsTasks.Cell(r, 4).Value = t.LastRunTimeUtc?.ToString("u") ?? "";
                wsTasks.Cell(r, 5).Value = t.NextRunTimeUtc?.ToString("u") ?? "";
                wsTasks.Cell(r, 6).Value = t.LastTaskResultText;
                wsTasks.Cell(r, 7).Value = t.NumberOfMissedRuns;
                wsTasks.Cell(r, 8).Value = t.Author;
                wsTasks.Cell(r, 9).Value = t.ActionsSummary;
            }
            wsTasks.Columns().AdjustToContents();

            var wsHist = wb.Worksheets.Add("TaskRunHistory");
            WriteHeaders(wsHist, "TaskName", "Path", "TimestampUtc", "EventId", "Outcome", "ResultCode", "Message");
            var hr = 2;
            foreach (var t in snapshot.ScheduledTasks)
            {
                foreach (var run in t.RunHistory)
                {
                    wsHist.Cell(hr, 1).Value = t.Name;
                    wsHist.Cell(hr, 2).Value = t.Path;
                    wsHist.Cell(hr, 3).Value = run.TimestampUtc.ToString("u");
                    wsHist.Cell(hr, 4).Value = run.EventId;
                    wsHist.Cell(hr, 5).Value = run.Outcome;
                    wsHist.Cell(hr, 6).Value = run.ResultCode;
                    wsHist.Cell(hr, 7).Value = run.Message;
                    hr++;
                }
            }
            wsHist.Columns(1, 6).AdjustToContents();
            wsHist.Column(7).Width = 70;
        }

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static void WriteHeaders(IXLWorksheet sheet, params string[] headers)
    {
        for (var i = 0; i < headers.Length; i++)
        {
            var cell = sheet.Cell(1, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
        }
    }
}
