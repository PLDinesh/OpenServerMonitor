using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.Agent.Buffer;

public sealed class BufferedMetricEntity
{
    public long Id { get; set; }
    public Guid BatchId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string PayloadJson { get; set; } = string.Empty;
}

public sealed class LogCursorEntity
{
    public string ChannelKey { get; set; } = string.Empty;
    public string CursorValue { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class AgentBufferDbContext(DbContextOptions<AgentBufferDbContext> options) : DbContext(options)
{
    public DbSet<BufferedMetricEntity> BufferedMetrics => Set<BufferedMetricEntity>();
    public DbSet<LogCursorEntity> LogCursors => Set<LogCursorEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BufferedMetricEntity>(e =>
        {
            e.ToTable("buffered_metrics");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.BatchId).IsRequired();
            e.Property(x => x.CreatedAtUtc).IsRequired();
            e.Property(x => x.PayloadJson).IsRequired();
            e.HasIndex(x => x.CreatedAtUtc);
        });

        modelBuilder.Entity<LogCursorEntity>(e =>
        {
            e.ToTable("log_cursors");
            e.HasKey(x => x.ChannelKey);
            e.Property(x => x.ChannelKey).HasMaxLength(128).IsRequired();
            e.Property(x => x.CursorValue).IsRequired();
            e.Property(x => x.UpdatedAtUtc).IsRequired();
        });
    }
}

/// <summary>
/// SQLite WAL-mode implementation of ILocalMetricBuffer (ADR-001 default).
/// </summary>
public sealed class SqliteLocalMetricBuffer : ILocalMetricBuffer
{
    private readonly IDbContextFactory<AgentBufferDbContext> _factory;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public SqliteLocalMetricBuffer(string databasePath)
    {
        var dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var options = new DbContextOptionsBuilder<AgentBufferDbContext>()
            .UseSqlite($"Data Source={databasePath};Cache=Shared")
            .Options;

        _factory = new SimpleDbContextFactory(options);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized) return;
        await _initLock.WaitAsync(cancellationToken);
        try
        {
            if (_initialized) return;
            await using var db = await _factory.CreateDbContextAsync(cancellationToken);
            await db.Database.EnsureCreatedAsync(cancellationToken);
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);
            await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=NORMAL;", cancellationToken);
            await db.Database.ExecuteSqlRawAsync("PRAGMA busy_timeout=5000;", cancellationToken);
            // Ensure log_cursors exists for upgrades of pre-existing SQLite buffer files
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS log_cursors (
                    "ChannelKey" TEXT NOT NULL PRIMARY KEY,
                    "CursorValue" TEXT NOT NULL,
                    "UpdatedAtUtc" TEXT NOT NULL
                );
                """, cancellationToken);
            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task EnqueueAsync(MetricBatchDto batch, CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        db.BufferedMetrics.Add(new BufferedMetricEntity
        {
            BatchId = batch.BatchId,
            CreatedAtUtc = batch.RecordedAtUtc == default ? DateTime.UtcNow : batch.RecordedAtUtc,
            PayloadJson = JsonSerializer.Serialize(batch)
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BufferedBatch>> PeekBatchAsync(int maxCount, CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        return await db.BufferedMetrics
            .AsNoTracking()
            .OrderBy(x => x.Id)
            .Take(maxCount)
            .Select(x => new BufferedBatch(x.Id, x.BatchId, x.CreatedAtUtc, x.PayloadJson))
            .ToListAsync(cancellationToken);
    }

    public async Task DeleteAcknowledgedAsync(IEnumerable<long> ids, CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);
        var idList = ids.ToList();
        if (idList.Count == 0) return;

        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        await db.BufferedMetrics
            .Where(x => idList.Contains(x.Id))
            .ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<int> PurgeOlderThanAsync(TimeSpan maxAge, CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);
        var cutoff = DateTime.UtcNow - maxAge;
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        return await db.BufferedMetrics
            .Where(x => x.CreatedAtUtc < cutoff)
            .ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<long> CountAsync(CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        return await db.BufferedMetrics.LongCountAsync(cancellationToken);
    }

    public async Task<string?> GetLogCursorAsync(string channelKey, CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var entity = await db.LogCursors.AsNoTracking().FirstOrDefaultAsync(x => x.ChannelKey == channelKey, cancellationToken);
        return entity?.CursorValue;
    }

    public async Task SetLogCursorAsync(string channelKey, string cursorValue, CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken);
        await using var db = await _factory.CreateDbContextAsync(cancellationToken);
        var existing = await db.LogCursors.FirstOrDefaultAsync(x => x.ChannelKey == channelKey, cancellationToken);
        if (existing is null)
        {
            db.LogCursors.Add(new LogCursorEntity
            {
                ChannelKey = channelKey,
                CursorValue = cursorValue,
                UpdatedAtUtc = DateTime.UtcNow
            });
        }
        else
        {
            existing.CursorValue = cursorValue;
            existing.UpdatedAtUtc = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private sealed class SimpleDbContextFactory(DbContextOptions<AgentBufferDbContext> options)
        : IDbContextFactory<AgentBufferDbContext>
    {
        public AgentBufferDbContext CreateDbContext() => new(options);
    }
}
