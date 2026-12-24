using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Agent.Collectors;

public interface IDiskSpaceAnalyzer
{
    Task<DiskAnalysisResultDto> AnalyzeAsync(DiskScanCommandDto command, CancellationToken cancellationToken = default);
}

/// <summary>
/// Strictly read-only, bounded directory tree analyzer (WinDirStat-style).
/// Never modifies files, skips reparse points/symlinks, respects Linux mount boundaries,
/// and enforces a timeout returning partial results cleanly if exceeded.
/// </summary>
public sealed class DiskSpaceAnalyzer(ILogger<DiskSpaceAnalyzer> logger) : IDiskSpaceAnalyzer
{
    public const int MaxChildrenPerNode = 20;
    public const int MaxExtensions = 25;
    public const int MaxLargestFiles = 50;

    private static readonly EnumerationOptions SafeEnumOptions = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false
    };

    private static readonly string[] LinuxVirtualRoots = ["/proc", "/sys", "/dev", "/run", "/snap"];

    public Task<DiskAnalysisResultDto> AnalyzeAsync(DiskScanCommandDto command, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => AnalyzeCore(command, cancellationToken), cancellationToken);
    }

    private DiskAnalysisResultDto AnalyzeCore(DiskScanCommandDto command, CancellationToken hostCt)
    {
        var startedAt = DateTime.UtcNow;
        var sw = Stopwatch.StartNew();
        var maxDepth = Math.Clamp(command.MaxDepth, 1, 6);
        var timeoutSeconds = Math.Clamp(command.TimeoutSeconds, 10, 600);

        var result = new DiskAnalysisResultDto
        {
            ScanId = command.ScanId,
            MountPoint = command.MountPoint,
            Status = DiskAnalysisStatus.Completed,
            StartedAtUtc = startedAt
        };

        if (string.IsNullOrWhiteSpace(command.MountPoint) || !Directory.Exists(command.MountPoint))
        {
            result.Status = DiskAnalysisStatus.Failed;
            result.ErrorMessage = $"Mount point '{command.MountPoint}' does not exist or is inaccessible.";
            result.CompletedAtUtc = DateTime.UtcNow;
            result.DurationMs = (int)sw.ElapsedMilliseconds;
            return result;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(hostCt);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var ct = timeoutCts.Token;

        var excludedMounts = OperatingSystem.IsLinux()
            ? LoadLinuxExcludedMounts(command.MountPoint)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var state = new ScanState();
        StorageNodeDto? rootNode = null;

        try
        {
            var rootInfo = new DirectoryInfo(command.MountPoint);
            rootNode = ScanDirectory(rootInfo, 0, maxDepth, excludedMounts, state, ct);
            if (state.TimedOut && !hostCt.IsCancellationRequested)
            {
                result.IsPartial = true;
                logger.LogWarning("Disk space scan for {MountPoint} timed out after {Seconds}s; returning partial tree ({Files} files).",
                    command.MountPoint, timeoutSeconds, state.TotalFiles);
            }
        }
        catch (OperationCanceledException) when (!hostCt.IsCancellationRequested)
        {
            result.IsPartial = true;
            logger.LogWarning("Disk space scan for {MountPoint} timed out after {Seconds}s; returning partial results.",
                command.MountPoint, timeoutSeconds);
        }
        catch (Exception ex) when (!hostCt.IsCancellationRequested)
        {
            result.Status = DiskAnalysisStatus.Failed;
            result.ErrorMessage = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
            logger.LogError(ex, "Disk space scan failed for {MountPoint}", command.MountPoint);
        }

        sw.Stop();
        result.DurationMs = (int)sw.ElapsedMilliseconds;
        result.CompletedAtUtc = DateTime.UtcNow;
        result.TotalScannedBytes = state.TotalBytes;
        result.TotalFiles = state.TotalFiles;
        result.TotalDirectories = state.TotalDirectories;
        result.SkippedDirectories = state.SkippedDirectories;
        result.RootNode = rootNode;

        var totalBytesForPct = Math.Max(1L, state.TotalBytes);
        result.TopExtensions = state.Extensions
            .OrderByDescending(kv => kv.Value.Bytes)
            .Take(MaxExtensions)
            .Select(kv => new ExtensionStatDto
            {
                Extension = kv.Key,
                TotalBytes = kv.Value.Bytes,
                FileCount = kv.Value.Count,
                PercentOfScanned = Math.Round((double)kv.Value.Bytes / totalBytesForPct * 100.0, 2)
            })
            .ToList();

        var largest = new List<LargestFileDto>(state.LargestFiles.Count);
        while (state.LargestFiles.Count > 0)
            largest.Add(state.LargestFiles.Dequeue());
        largest.Reverse();
        result.LargestFiles = largest;

        return result;
    }

    private StorageNodeDto ScanDirectory(
        DirectoryInfo dir,
        int depth,
        int maxDepth,
        HashSet<string> excludedMounts,
        ScanState state,
        CancellationToken ct)
    {
        var node = new StorageNodeDto
        {
            Name = string.IsNullOrEmpty(dir.Name) ? dir.FullName : dir.Name,
            Path = dir.FullName,
            IsDirectory = true
        };

        var keepChildren = depth < maxDepth;
        var children = keepChildren ? new List<StorageNodeDto>() : null;

        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = dir.EnumerateFileSystemInfos("*", SafeEnumOptions);
        }
        catch
        {
            state.SkippedDirectories++;
            return node;
        }

        foreach (var entry in entries)
        {
            if (ct.IsCancellationRequested || state.TimedOut)
            {
                state.TimedOut = true;
                break;
            }

            try
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;

                if (entry is DirectoryInfo subDir)
                {
                    if (excludedMounts.Count > 0 && IsExcludedMount(subDir.FullName, excludedMounts))
                        continue;

                    state.TotalDirectories++;
                    var childNode = ScanDirectory(subDir, depth + 1, maxDepth, excludedMounts, state, ct);
                    node.SizeBytes += childNode.SizeBytes;
                    node.FileCount += childNode.FileCount;
                    node.DirectoryCount += 1 + childNode.DirectoryCount;

                    if (children is not null && childNode.SizeBytes > 0)
                        children.Add(childNode);

                    if (state.TimedOut)
                        break;
                }
                else if (entry is FileInfo file)
                {
                    var len = file.Length;
                    var ext = NormalizeExtension(file.Extension);
                    node.SizeBytes += len;
                    node.FileCount++;
                    state.TotalBytes += len;
                    state.TotalFiles++;

                    if (state.Extensions.TryGetValue(ext, out var agg))
                        state.Extensions[ext] = (agg.Bytes + len, agg.Count + 1);
                    else
                        state.Extensions[ext] = (len, 1);

                    TrackLargestFile(state.LargestFiles, file, ext, len);

                    if (children is not null && len > 0)
                    {
                        children.Add(new StorageNodeDto
                        {
                            Name = file.Name,
                            Path = file.FullName,
                            SizeBytes = len,
                            FileCount = 1,
                            IsDirectory = false,
                            Extension = ext
                        });
                    }
                }
            }
            catch
            {
                state.SkippedDirectories++;
            }
        }

        if (children is not null && children.Count > 0)
        {
            children.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
            if (children.Count > MaxChildrenPerNode)
            {
                var top = children.Take(MaxChildrenPerNode).ToList();
                var rest = children.Skip(MaxChildrenPerNode).ToList();
                top.Add(new StorageNodeDto
                {
                    Name = $"Other ({rest.Count} items)",
                    Path = dir.FullName,
                    SizeBytes = rest.Sum(x => x.SizeBytes),
                    FileCount = rest.Sum(x => x.FileCount),
                    DirectoryCount = rest.Sum(x => x.IsDirectory ? 1 + x.DirectoryCount : 0),
                    IsDirectory = false
                });
                node.Children = top;
            }
            else
            {
                node.Children = children;
            }
        }

        return node;
    }

    private static void TrackLargestFile(PriorityQueue<LargestFileDto, long> heap, FileInfo file, string ext, long len)
    {
        if (heap.Count < MaxLargestFiles)
        {
            heap.Enqueue(new LargestFileDto
            {
                Name = file.Name,
                FullPath = file.FullName,
                SizeBytes = len,
                Extension = ext,
                LastModifiedUtc = file.LastWriteTimeUtc
            }, len);
            return;
        }

        if (heap.TryPeek(out _, out var minSize) && len > minSize)
        {
            heap.DequeueEnqueue(new LargestFileDto
            {
                Name = file.Name,
                FullPath = file.FullName,
                SizeBytes = len,
                Extension = ext,
                LastModifiedUtc = file.LastWriteTimeUtc
            }, len);
        }
    }

    private static string NormalizeExtension(string? ext)
    {
        if (string.IsNullOrWhiteSpace(ext)) return "(no ext)";
        return ext.Trim().ToLowerInvariant();
    }

    private static HashSet<string> LoadLinuxExcludedMounts(string targetMount)
    {
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        var normalizedTarget = targetMount.TrimEnd('/');
        if (string.IsNullOrEmpty(normalizedTarget)) normalizedTarget = "/";

        foreach (var v in LinuxVirtualRoots)
        {
            if (!normalizedTarget.Equals(v, StringComparison.Ordinal))
                excluded.Add(v);
        }

        try
        {
            if (File.Exists("/proc/mounts"))
            {
                foreach (var line in File.ReadLines("/proc/mounts"))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 2) continue;
                    var mp = parts[1].TrimEnd('/');
                    if (string.IsNullOrEmpty(mp)) continue;
                    if (mp.Equals(normalizedTarget, StringComparison.Ordinal)) continue;

                    if (normalizedTarget == "/" || mp.StartsWith(normalizedTarget + "/", StringComparison.Ordinal))
                        excluded.Add(mp);
                }
            }
        }
        catch { }

        return excluded;
    }

    private static bool IsExcludedMount(string fullPath, HashSet<string> excludedMounts)
    {
        var normalized = fullPath.TrimEnd('/');
        return excludedMounts.Contains(normalized);
    }

    private sealed class ScanState
    {
        public bool TimedOut;
        public long TotalBytes;
        public long TotalFiles;
        public long TotalDirectories;
        public int SkippedDirectories;
        public readonly Dictionary<string, (long Bytes, long Count)> Extensions = new(StringComparer.OrdinalIgnoreCase);
        public readonly PriorityQueue<LargestFileDto, long> LargestFiles = new();
    }
}
