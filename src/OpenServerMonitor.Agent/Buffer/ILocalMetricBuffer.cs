using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Agent.Buffer;

public sealed record BufferedBatch(long Id, Guid BatchId, DateTime CreatedAtUtc, string PayloadJson);

/// <summary>
/// Local durable buffer for agent metric snapshots (ADR-001).
/// Default implementation uses SQLite in WAL mode with 48-hour retention.
/// </summary>
public interface ILocalMetricBuffer
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task EnqueueAsync(MetricBatchDto batch, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BufferedBatch>> PeekBatchAsync(int maxCount, CancellationToken cancellationToken = default);
    Task DeleteAcknowledgedAsync(IEnumerable<long> ids, CancellationToken cancellationToken = default);
    Task<int> PurgeOlderThanAsync(TimeSpan maxAge, CancellationToken cancellationToken = default);
    Task<long> CountAsync(CancellationToken cancellationToken = default);
    Task<string?> GetLogCursorAsync(string channelKey, CancellationToken cancellationToken = default);
    Task SetLogCursorAsync(string channelKey, string cursorValue, CancellationToken cancellationToken = default);
}
