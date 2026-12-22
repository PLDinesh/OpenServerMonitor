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
}
