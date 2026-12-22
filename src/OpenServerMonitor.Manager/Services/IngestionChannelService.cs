using System.Threading.Channels;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Manager.Services;

public sealed record MetricBatchEnvelope(
    MetricBatchDto Batch,
    DateTime ReceivedAtUtc,
    string Hostname,
    string DisplayName,
    double CpuThreshold,
    double MemoryThreshold,
    double DiskThreshold,
    List<string> ExcludedDisks,
    string? GoogleChatWebhookEncrypted,
    string? TeamsWebhookEncrypted,
    bool EmailAlertsEnabled,
    string? EmailRecipients);

public sealed class ManagerOptions
{
    public const string SectionName = "Manager";

    public int ChannelCapacity { get; set; } = 10_000;
    public int IngestionWorkerCount { get; set; } = 4;
    public int MaxWriteBatchSize { get; set; } = 500;
    public int WriteFlushIntervalMs { get; set; } = 1000;
    public int LastSeenFlushSeconds { get; set; } = 10;
    public int HeartbeatCheckSeconds { get; set; } = 30;
    public int PartitionRetentionDays { get; set; } = 30;
    public int PartitionDaysAhead { get; set; } = 7;
}

public sealed class IngestionChannelService
{
    private readonly Channel<MetricBatchEnvelope> _channel;
    private long _approximateDepth;

    public IngestionChannelService(int capacity)
    {
        _channel = Channel.CreateBounded<MetricBatchEnvelope>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        });
    }

    public ChannelReader<MetricBatchEnvelope> Reader => _channel.Reader;
    public long ApproximateDepth => Interlocked.Read(ref _approximateDepth);

    public async ValueTask EnqueueAsync(MetricBatchEnvelope envelope, CancellationToken ct)
    {
        await _channel.Writer.WriteAsync(envelope, ct);
        Interlocked.Increment(ref _approximateDepth);
    }

    public void MarkDequeued(int count = 1) => Interlocked.Add(ref _approximateDepth, -count);
}
