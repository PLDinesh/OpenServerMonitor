using System.IO.Compression;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NLog;
using NLog.Web;
using OpenServerMonitor.Data;
using OpenServerMonitor.Manager.Services;
using OpenServerMonitor.Shared;
using OpenServerMonitor.Shared.Crypto;
using OpenServerMonitor.Shared.Models;

var nlogLogger = LogManager.Setup().LoadConfigurationFromAppSettings().GetCurrentClassLogger();
try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Logging.ClearProviders();
    builder.Logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Trace);
    builder.Host.UseNLog();

    builder.Services.AddWindowsService(o => o.ServiceName = "OpenServerMonitor Manager");
builder.Services.AddSystemd();

builder.Services.Configure<ManagerOptions>(builder.Configuration.GetSection(ManagerOptions.SectionName));
var managerOpts = builder.Configuration.GetSection(ManagerOptions.SectionName).Get<ManagerOptions>() ?? new ManagerOptions();

var connStr = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=openservermonitor;Username=osm;Password=osm_dev_password";

builder.Services.AddDbContext<OpenServerMonitorDbContext>(options =>
    options.UseNpgsql(connStr));

builder.Services.AddDataProtection()
    .SetApplicationName(Constants.ApplicationName)
    .PersistKeysToDbContext<OpenServerMonitorDbContext>();

builder.Services.AddHttpClient("WebhookClient", c => c.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton(new IngestionChannelService(managerOpts.ChannelCapacity));
builder.Services.AddSingleton<AgentLastSeenTracker>();
builder.Services.AddSingleton<NotificationDispatcher>();

var workerCount = Math.Clamp(managerOpts.IngestionWorkerCount, 1, 16);
for (var i = 0; i < workerCount; i++)
{
    var id = i + 1;
    builder.Services.AddSingleton<IHostedService>(sp => new MetricIngestionWorker(
        id,
        sp.GetRequiredService<IngestionChannelService>(),
        sp.GetRequiredService<NotificationDispatcher>(),
        sp.GetRequiredService<IServiceScopeFactory>(),
        sp.GetRequiredService<IOptions<ManagerOptions>>(),
        sp.GetRequiredService<ILogger<MetricIngestionWorker>>()));
}

builder.Services.AddHostedService<AgentLastSeenFlusherWorker>();
builder.Services.AddHostedService<HeartbeatMonitorWorker>();
builder.Services.AddHostedService<PartitionMaintenanceWorker>();

var app = builder.Build();

// Ensure schema & partitions on startup (retry briefly while Postgres warms up in containers)
await InitializeDatabaseAsync(app.Services, app.Logger);

app.MapGet("/health", async (OpenServerMonitorDbContext db, IngestionChannelService channel, CancellationToken ct) =>
{
    var dbOk = await db.Database.CanConnectAsync(ct);
    var statusCode = dbOk ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable;
    return Results.Json(new
    {
        status = dbOk ? "healthy" : "unhealthy",
        database = dbOk ? "connected" : "unreachable",
        channelDepth = channel.ApproximateDepth
    }, statusCode: statusCode);
});

app.MapPost("/api/v1/ingest", async (
    HttpRequest request,
    OpenServerMonitorDbContext db,
    IngestionChannelService channel,
    AgentLastSeenTracker lastSeenTracker,
    CancellationToken ct) =>
{
    if (!request.Headers.TryGetValue(Constants.HeaderAgentId, out var agentIdRaw) ||
        !Guid.TryParse(agentIdRaw.FirstOrDefault(), out var agentId))
    {
        return Results.Unauthorized();
    }

    if (!request.Headers.TryGetValue(Constants.HeaderTimestamp, out var tsRaw) ||
        !long.TryParse(tsRaw.FirstOrDefault(), out var unixTs))
    {
        return Results.Unauthorized();
    }

    if (!request.Headers.TryGetValue(Constants.HeaderSignature, out var sigRaw) ||
        string.IsNullOrWhiteSpace(sigRaw.FirstOrDefault()))
    {
        return Results.Unauthorized();
    }

    var agent = await db.Agents.FirstOrDefaultAsync(a => a.Id == agentId && a.IsActive, ct);
    if (agent is null)
        return Results.Unauthorized();

    // Read body (decompress gzip if present)
    byte[] rawBody;
    if (request.Headers.ContentEncoding.Any(e => string.Equals(e, "gzip", StringComparison.OrdinalIgnoreCase)))
    {
        await using var gzip = new GZipStream(request.Body, CompressionMode.Decompress);
        using var ms = new MemoryStream();
        await gzip.CopyToAsync(ms, ct);
        rawBody = ms.ToArray();
    }
    else
    {
        using var ms = new MemoryStream();
        await request.Body.CopyToAsync(ms, ct);
        rawBody = ms.ToArray();
    }

    var verification = Ed25519KeyHelper.VerifyRequest(
        agent.PublicKey,
        agent.PendingPublicKey,
        agentId,
        unixTs,
        sigRaw.First()!,
        rawBody);

    if (!verification.IsValid)
        return Results.Unauthorized();

    // Zero-downtime key rotation promotion
    if (verification.UsedPendingKey && !string.IsNullOrWhiteSpace(agent.PendingPublicKey))
    {
        agent.PublicKey = agent.PendingPublicKey;
        agent.PendingPublicKey = null;
        agent.KeyRotatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    var batch = JsonSerializer.Deserialize<MetricBatchDto>(rawBody,
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    if (batch is null)
        return Results.BadRequest(new { error = "Invalid JSON payload." });

    batch.AgentId = agentId;
    if (batch.RecordedAtUtc == default) batch.RecordedAtUtc = DateTime.UtcNow;

    var excludedDisks = ParseExcludedDisks(agent.ExcludedDisksJson);
    var now = DateTime.UtcNow;
    lastSeenTracker.Record(batch, now);

    var envelope = new MetricBatchEnvelope(
        batch,
        now,
        agent.Hostname,
        agent.DisplayName,
        agent.CpuAlertThreshold,
        agent.MemoryAlertThreshold,
        agent.DiskAlertThreshold,
        excludedDisks,
        agent.GoogleChatWebhookEncrypted,
        agent.TeamsWebhookEncrypted,
        agent.EmailAlertsEnabled,
        agent.EmailRecipients);

    await channel.EnqueueAsync(envelope, ct);

    var pendingScans = await db.AgentDiskAnalyses
        .Where(x => x.AgentId == agentId && x.Status == DiskAnalysisStatus.Pending)
        .ToListAsync(ct);
    var scanCommands = new List<DiskScanCommandDto>();
    if (pendingScans.Count > 0)
    {
        foreach (var s in pendingScans)
        {
            s.Status = DiskAnalysisStatus.Running;
            s.UpdatedAtUtc = now;
            scanCommands.Add(new DiskScanCommandDto
            {
                ScanId = s.Id,
                MountPoint = s.MountPoint,
                MaxDepth = s.MaxDepth,
                TimeoutSeconds = 120
            });
        }
        await db.SaveChangesAsync(ct);
    }

    var pendingSvcLogs = await db.AgentServiceLogRequests
        .Where(x => x.AgentId == agentId && x.Status == "Pending")
        .ToListAsync(ct);
    var svcLogCommands = new List<ServiceLogCommandDto>();
    if (pendingSvcLogs.Count > 0)
    {
        foreach (var r in pendingSvcLogs)
        {
            r.Status = "Running";
            r.UpdatedAtUtc = now;
            svcLogCommands.Add(new ServiceLogCommandDto
            {
                RequestId = r.Id,
                ServiceName = r.ServiceName,
                MaxLines = r.MaxLines
            });
        }
        await db.SaveChangesAsync(ct);
    }

    return Results.Accepted(value: new IngestResponseDto
    {
        Accepted = true,
        BatchId = batch.BatchId,
        Config = new AgentConfigDto
        {
            ConfigVersion = agent.ConfigVersion,
            CollectionIntervalSeconds = agent.CollectionIntervalSeconds,
            ExcludedDisks = excludedDisks,
            LogCollectionEnabled = agent.LogCollectionEnabled,
            MinLogLevel = agent.MinLogLevel,
            LogChannels = ParseExcludedDisks(agent.LogChannelsJson)
        },
        PendingDiskScans = scanCommands,
        PendingServiceLogRequests = svcLogCommands
    });
});

    await app.RunAsync();
}
catch (Exception ex)
{
    nlogLogger.Error(ex, "OpenServerMonitor Manager terminated unexpectedly.");
    throw;
}
finally
{
    LogManager.Shutdown();
}

static List<string> ParseExcludedDisks(string? json)
{
    if (string.IsNullOrWhiteSpace(json)) return [];
    try { return JsonSerializer.Deserialize<List<string>>(json) ?? []; }
    catch { return []; }
}

static async Task InitializeDatabaseAsync(IServiceProvider services, Microsoft.Extensions.Logging.ILogger logger)
{
    for (var attempt = 1; attempt <= 10; attempt++)
    {
        try
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OpenServerMonitorDbContext>();
            await PartitionSqlHelper.EnsureSchemaAndPartitionsAsync(db);
            logger.LogInformation("Database schema and daily partitions verified.");
            return;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Database initialization attempt {Attempt}/10 failed; retrying in 2s...", attempt);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}
