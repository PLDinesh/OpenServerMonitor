using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenServerMonitor.Agent.Buffer;
using OpenServerMonitor.Agent.Collectors;
using OpenServerMonitor.Shared;
using OpenServerMonitor.Shared.Crypto;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Agent.Services;

public sealed class MetricCollectionWorker(
    IMetricCollector collector,
    ISystemLogCollector systemLogCollector,
    ISystemInfoCollector systemInfoCollector,
    IDiskHealthCollector diskHealthCollector,
    IServiceCollector serviceCollector,
    ILocalMetricBuffer buffer,
    AwsImdsMetadataProvider awsMetadataProvider,
    AgentRuntimeState runtimeState,
    IOptions<AgentOptions> options,
    ILogger<MetricCollectionWorker> logger) : BackgroundService
{
    private DateTime _lastInventoryUtc = DateTime.MinValue;
    private DateTime _lastDiskHealthUtc = DateTime.MinValue;
    private DateTime _lastServicesUtc = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await buffer.InitializeAsync(stoppingToken);
        var agentId = options.Value.AgentId ?? Guid.Empty;
        var awsMeta = await awsMetadataProvider.GetMetadataAsync(options.Value.EnableAwsMetadata, stoppingToken);
        var inventoryInterval = TimeSpan.FromMinutes(Math.Max(15, options.Value.InventoryIntervalMinutes));
        var diskHealthInterval = TimeSpan.FromMinutes(Math.Max(5, options.Value.DiskHealthIntervalMinutes));
        var servicesInterval = TimeSpan.FromMinutes(Math.Max(1, options.Value.ServicesIntervalMinutes));

        logger.LogInformation("MetricCollectionWorker started (AgentId={AgentId}, Interval={Interval}s, InventoryInterval={InvMin}m, DiskHealthInterval={DhMin}m, ServicesInterval={SvcMin}m)",
            agentId, runtimeState.CollectionIntervalSeconds, inventoryInterval.TotalMinutes, diskHealthInterval.TotalMinutes, servicesInterval.TotalMinutes);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var snapshot = await collector.CollectAsync(agentId, runtimeState.ExcludedDisks, awsMeta, stoppingToken);
                if (runtimeState.LogCollectionEnabled)
                {
                    snapshot.SystemLogs = await systemLogCollector.CollectAsync(runtimeState, buffer, stoppingToken);
                }

                if (DateTime.UtcNow - _lastInventoryUtc >= inventoryInterval)
                {
                    _lastInventoryUtc = DateTime.UtcNow;
                    snapshot.SystemInfo = await systemInfoCollector.CollectAsync(stoppingToken);
                }

                if (DateTime.UtcNow - _lastDiskHealthUtc >= diskHealthInterval)
                {
                    _lastDiskHealthUtc = DateTime.UtcNow;
                    snapshot.PhysicalDisks = await diskHealthCollector.CollectAsync(stoppingToken);
                }

                if (DateTime.UtcNow - _lastServicesUtc >= servicesInterval)
                {
                    _lastServicesUtc = DateTime.UtcNow;
                    snapshot.ServicesSnapshot = await serviceCollector.CollectAsync(stoppingToken);
                }

                var completedScans = runtimeState.DrainDiskAnalysisResults();
                if (completedScans.Count > 0)
                {
                    snapshot.DiskAnalysisResults = completedScans;
                }

                var completedServiceLogs = runtimeState.DrainServiceLogResults();
                if (completedServiceLogs.Count > 0)
                {
                    snapshot.ServiceLogResults = completedServiceLogs;
                }

                await buffer.EnqueueAsync(snapshot, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error collecting metric snapshot.");
            }

            await Task.Delay(TimeSpan.FromSeconds(runtimeState.CollectionIntervalSeconds), stoppingToken);
        }
    }
}

public sealed class MetricPushWorker(
    ILocalMetricBuffer buffer,
    KeyStoreService keyStore,
    AgentRuntimeState runtimeState,
    IHttpClientFactory httpClientFactory,
    IOptions<AgentOptions> options,
    ILogger<MetricPushWorker> logger) : BackgroundService
{
    private int _consecutiveFailures;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opts = options.Value;
        logger.LogInformation("MetricPushWorker started (ManagerUrl={Url})", opts.ManagerUrl);

        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(Math.Max(5, opts.PushIntervalSeconds));

            try
            {
                if (opts.AgentId is null || opts.AgentId == Guid.Empty)
                {
                    logger.LogWarning("AgentId is not configured. Waiting before retrying push...");
                    await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                    continue;
                }

                if (!keyStore.KeysExist())
                {
                    logger.LogWarning("Ed25519 keys not found. Run 'openservermonitor-agent init' and register the public key.");
                    await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                    continue;
                }

                var pending = await buffer.PeekBatchAsync(opts.MaxBatchSize, stoppingToken);
                if (pending.Count > 0)
                {
                    var ackIds = new List<long>();
                    var privateKey = keyStore.ReadPrivateKey();
                    var client = httpClientFactory.CreateClient("ManagerClient");
                    var endpoint = $"{opts.ManagerUrl.TrimEnd('/')}/api/v1/ingest";

                    foreach (var item in pending)
                    {
                        var ok = await PushSingleAsync(client, endpoint, opts.AgentId.Value, privateKey, item, stoppingToken);
                        if (!ok)
                        {
                            _consecutiveFailures++;
                            delay = ComputeBackoffWithJitter(_consecutiveFailures);
                            logger.LogWarning("Push failed; backing off for {Delay}s (attempt #{Attempt})",
                                Math.Round(delay.TotalSeconds, 1), _consecutiveFailures);
                            break;
                        }
                        _consecutiveFailures = 0;
                        ackIds.Add(item.Id);
                    }

                    if (ackIds.Count > 0)
                    {
                        await buffer.DeleteAcknowledgedAsync(ackIds, stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _consecutiveFailures++;
                delay = ComputeBackoffWithJitter(_consecutiveFailures);
                logger.LogError(ex, "Unexpected error pushing metrics; backing off for {Delay}s",
                    Math.Round(delay.TotalSeconds, 1));
            }

            await Task.Delay(delay, stoppingToken);
        }
    }

    private async Task<bool> PushSingleAsync(
        HttpClient client,
        string endpoint,
        Guid agentId,
        string privateKeyBase64,
        BufferedBatch item,
        CancellationToken ct)
    {
        var rawBytes = Encoding.UTF8.GetBytes(item.PayloadJson);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signature = Ed25519KeyHelper.SignRequest(privateKeyBase64, agentId, timestamp, rawBytes);

        using var ms = new MemoryStream();
        await using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        {
            await gzip.WriteAsync(rawBytes, ct);
        }
        var compressedBytes = ms.ToArray();

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(compressedBytes)
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        req.Content.Headers.ContentEncoding.Add("gzip");
        req.Headers.Add(Constants.HeaderAgentId, agentId.ToString("D"));
        req.Headers.Add(Constants.HeaderTimestamp, timestamp.ToString());
        req.Headers.Add(Constants.HeaderSignature, signature);

        using var resp = await client.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            logger.LogWarning("Manager returned HTTP {Status} for batch {BatchId}", (int)resp.StatusCode, item.BatchId);
            return false;
        }

        var responseBody = await resp.Content.ReadAsStringAsync(ct);
        if (!string.IsNullOrWhiteSpace(responseBody))
        {
            var ingestResp = JsonSerializer.Deserialize<IngestResponseDto>(responseBody,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            runtimeState.ApplyConfig(ingestResp?.Config);
            runtimeState.EnqueueDiskScans(ingestResp?.PendingDiskScans);
            runtimeState.EnqueueServiceLogRequests(ingestResp?.PendingServiceLogRequests);
        }

        return true;
    }

    private static TimeSpan ComputeBackoffWithJitter(int attempt)
    {
        var expSeconds = Math.Min(300, Math.Pow(2, Math.Min(attempt, 8)) * 5);
        var jitter = Random.Shared.NextDouble() * 3.0;
        return TimeSpan.FromSeconds(expSeconds + jitter);
    }
}

public sealed class BufferRetentionWorker(
    ILocalMetricBuffer buffer,
    IOptions<AgentOptions> options,
    ILogger<BufferRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retention = TimeSpan.FromHours(Math.Max(1, options.Value.RetentionHours));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var deleted = await buffer.PurgeOlderThanAsync(retention, stoppingToken);
                if (deleted > 0)
                    logger.LogInformation("Purged {Count} buffered metric snapshots older than {Hours}h", deleted, retention.TotalHours);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error during local buffer retention purge.");
            }

            await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
        }
    }
}

public sealed class DiskSpaceAnalyzerWorker(
    IDiskSpaceAnalyzer analyzer,
    AgentRuntimeState runtimeState,
    ILogger<DiskSpaceAnalyzerWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("DiskSpaceAnalyzerWorker started (on-demand read-only scans).");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (runtimeState.TryDequeueDiskScan(out var command))
                {
                    logger.LogInformation("Starting read-only disk space scan {ScanId} for {MountPoint} (MaxDepth={MaxDepth})",
                        command.ScanId, command.MountPoint, command.MaxDepth);
                    var result = await analyzer.AnalyzeAsync(command, stoppingToken);
                    runtimeState.EnqueueDiskAnalysisResult(result);
                    logger.LogInformation("Completed disk space scan {ScanId} for {MountPoint}: {Status} ({Files} files, {Bytes} bytes, {Duration}ms, Partial={Partial})",
                        result.ScanId, result.MountPoint, result.Status, result.TotalFiles, result.TotalScannedBytes, result.DurationMs, result.IsPartial);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Unexpected error in DiskSpaceAnalyzerWorker.");
            }

            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }
}

public sealed class ServiceLogFetchWorker(
    IServiceCollector serviceCollector,
    AgentRuntimeState runtimeState,
    ILogger<ServiceLogFetchWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("ServiceLogFetchWorker started (on-demand read-only service logs).");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (runtimeState.TryDequeueServiceLogRequest(out var command))
                {
                    logger.LogInformation("Fetching logs for service '{ServiceName}' (RequestId={RequestId})", command.ServiceName, command.RequestId);
                    var result = await serviceCollector.FetchServiceLogsAsync(command, stoppingToken);
                    runtimeState.EnqueueServiceLogResult(result);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Unexpected error in ServiceLogFetchWorker.");
            }

            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }
}
