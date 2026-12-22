using System.Text;
using System.Text.Json;
using OpenServerMonitor.Shared.Crypto;
using OpenServerMonitor.Shared.Models;
using Xunit;

namespace OpenServerMonitor.Shared.Tests;

public sealed class Ed25519KeyHelperTests
{
    [Fact]
    public void SignAndVerify_ValidRequest_Succeeds()
    {
        var kp = Ed25519KeyHelper.GenerateKeyPair();
        var agentId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var body = Encoding.UTF8.GetBytes("{\"hello\":\"world\"}");

        var sig = Ed25519KeyHelper.SignRequest(kp.PrivateKeyBase64, agentId, now.ToUnixTimeSeconds(), body);
        var result = Ed25519KeyHelper.VerifyRequest(kp.PublicKeyBase64, null, agentId, now.ToUnixTimeSeconds(), sig, body, now);

        Assert.True(result.IsValid);
        Assert.False(result.UsedPendingKey);
        Assert.Null(result.Error);
    }

    [Fact]
    public void Verify_TamperedBody_Fails()
    {
        var kp = Ed25519KeyHelper.GenerateKeyPair();
        var agentId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var body = Encoding.UTF8.GetBytes("{\"cpu\":10}");
        var tampered = Encoding.UTF8.GetBytes("{\"cpu\":99}");

        var sig = Ed25519KeyHelper.SignRequest(kp.PrivateKeyBase64, agentId, now.ToUnixTimeSeconds(), body);
        var result = Ed25519KeyHelper.VerifyRequest(kp.PublicKeyBase64, null, agentId, now.ToUnixTimeSeconds(), sig, tampered, now);

        Assert.False(result.IsValid);
    }

    [Fact]
    public void Verify_OutsideReplayWindow_Fails()
    {
        var kp = Ed25519KeyHelper.GenerateKeyPair();
        var agentId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var staleTimestamp = now.AddSeconds(-120).ToUnixTimeSeconds();
        var body = Encoding.UTF8.GetBytes("{}");

        var sig = Ed25519KeyHelper.SignRequest(kp.PrivateKeyBase64, agentId, staleTimestamp, body);
        var result = Ed25519KeyHelper.VerifyRequest(kp.PublicKeyBase64, null, agentId, staleTimestamp, sig, body, now);

        Assert.False(result.IsValid);
        Assert.Contains("replay", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Verify_DualKeyRotation_ReportsPendingKeyUsed()
    {
        var oldKp = Ed25519KeyHelper.GenerateKeyPair();
        var newKp = Ed25519KeyHelper.GenerateKeyPair();
        var agentId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var body = Encoding.UTF8.GetBytes("{\"ok\":true}");

        var sig = Ed25519KeyHelper.SignRequest(newKp.PrivateKeyBase64, agentId, now.ToUnixTimeSeconds(), body);
        var result = Ed25519KeyHelper.VerifyRequest(
            oldKp.PublicKeyBase64,
            newKp.PublicKeyBase64,
            agentId,
            now.ToUnixTimeSeconds(),
            sig,
            body,
            now);

        Assert.True(result.IsValid);
        Assert.True(result.UsedPendingKey);
    }

    [Fact]
    public void IsValidPublicKey_ValidatesFormatAndLength()
    {
        var kp = Ed25519KeyHelper.GenerateKeyPair();
        Assert.True(Ed25519KeyHelper.IsValidPublicKey(kp.PublicKeyBase64));
        Assert.False(Ed25519KeyHelper.IsValidPublicKey("not-a-key"));
        Assert.False(Ed25519KeyHelper.IsValidPublicKey(Convert.ToBase64String(new byte[16])));
        Assert.False(Ed25519KeyHelper.IsValidPublicKey(""));
    }

    [Fact]
    public void MetricBatchDto_RoundTripsThroughJson()
    {
        var batch = new MetricBatchDto
        {
            AgentId = Guid.NewGuid(),
            Hostname = "srv-01",
            OsType = OsPlatformType.Linux,
            Cpu = new CpuMetricDto { TotalPercent = 42.5, CoreCount = 4, PerCorePercent = [10, 20, 30, 40] },
            Memory = new MemoryMetricDto { TotalBytes = 16_000_000_000, UsedBytes = 8_000_000_000, UsedPercent = 50 }
        };

        var json = JsonSerializer.Serialize(batch);
        var roundTripped = JsonSerializer.Deserialize<MetricBatchDto>(json);

        Assert.NotNull(roundTripped);
        Assert.Equal(batch.AgentId, roundTripped!.AgentId);
        Assert.Equal("srv-01", roundTripped.Hostname);
        Assert.Equal(42.5, roundTripped.Cpu!.TotalPercent);
        Assert.Equal(4, roundTripped.Cpu.PerCorePercent.Length);
    }
}
