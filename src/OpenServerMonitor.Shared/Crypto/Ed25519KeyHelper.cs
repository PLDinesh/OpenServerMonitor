using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace OpenServerMonitor.Shared.Crypto;

public sealed record Ed25519KeyPair(string PublicKeyBase64, string PrivateKeyBase64);

public sealed record SignatureVerificationResult(bool IsValid, bool UsedPendingKey, string? Error = null);

public static class Ed25519KeyHelper
{
    /// <summary>
    /// Generates a new Ed25519 asymmetric key pair using pure managed BouncyCastle cryptography.
    /// Public and private keys are encoded as Base64 raw 32-byte keys.
    /// </summary>
    public static Ed25519KeyPair GenerateKeyPair()
    {
        var generator = new Ed25519KeyPairGenerator();
        generator.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        var keyPair = generator.GenerateKeyPair();

        var publicKey = (Ed25519PublicKeyParameters)keyPair.Public;
        var privateKey = (Ed25519PrivateKeyParameters)keyPair.Private;

        return new Ed25519KeyPair(
            Convert.ToBase64String(publicKey.GetEncoded()),
            Convert.ToBase64String(privateKey.GetEncoded()));
    }

    /// <summary>
    /// Computes the canonical message string to be signed: "{agentId}\n{unixTimestamp}\n{sha256HexLower}".
    /// </summary>
    public static byte[] BuildCanonicalPayload(Guid agentId, long unixTimestamp, ReadOnlySpan<byte> body)
    {
        var bodyHash = Convert.ToHexStringLower(SHA256.HashData(body));
        var canonical = $"{agentId:D}\n{unixTimestamp}\n{bodyHash}";
        return Encoding.UTF8.GetBytes(canonical);
    }

    /// <summary>
    /// Signs an ingestion request using the agent's Base64-encoded Ed25519 private key.
    /// </summary>
    public static string SignRequest(string privateKeyBase64, Guid agentId, long unixTimestamp, ReadOnlySpan<byte> body)
    {
        var privateKeyBytes = Convert.FromBase64String(privateKeyBase64.Trim());
        var privateKey = new Ed25519PrivateKeyParameters(privateKeyBytes, 0);
        var payload = BuildCanonicalPayload(agentId, unixTimestamp, body);

        var signer = new Ed25519Signer();
        signer.Init(true, privateKey);
        signer.BlockUpdate(payload, 0, payload.Length);
        return Convert.ToBase64String(signer.GenerateSignature());
    }

    /// <summary>
    /// Verifies a signed request with replay-window protection and optional dual-key rotation support.
    /// </summary>
    public static SignatureVerificationResult VerifyRequest(
        string? primaryPublicKeyBase64,
        string? pendingPublicKeyBase64,
        Guid agentId,
        long unixTimestamp,
        string signatureBase64,
        ReadOnlySpan<byte> body,
        DateTimeOffset? nowUtc = null,
        int replayWindowSeconds = Constants.SignatureReplayWindowSeconds)
    {
        var now = (nowUtc ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        if (Math.Abs(now - unixTimestamp) > replayWindowSeconds)
        {
            return new SignatureVerificationResult(false, false, "Request timestamp outside allowed replay window.");
        }

        byte[] signatureBytes;
        try
        {
            signatureBytes = Convert.FromBase64String(signatureBase64.Trim());
        }
        catch (FormatException)
        {
            return new SignatureVerificationResult(false, false, "Invalid Base64 signature format.");
        }

        var payload = BuildCanonicalPayload(agentId, unixTimestamp, body);

        if (!string.IsNullOrWhiteSpace(primaryPublicKeyBase64) &&
            VerifyRaw(primaryPublicKeyBase64, payload, signatureBytes))
        {
            return new SignatureVerificationResult(true, UsedPendingKey: false);
        }

        if (!string.IsNullOrWhiteSpace(pendingPublicKeyBase64) &&
            VerifyRaw(pendingPublicKeyBase64, payload, signatureBytes))
        {
            return new SignatureVerificationResult(true, UsedPendingKey: true);
        }

        return new SignatureVerificationResult(false, false, "Ed25519 signature verification failed.");
    }

    public static bool IsValidPublicKey(string? publicKeyBase64)
    {
        if (string.IsNullOrWhiteSpace(publicKeyBase64))
            return false;

        try
        {
            var bytes = Convert.FromBase64String(publicKeyBase64.Trim());
            if (bytes.Length != Ed25519PublicKeyParameters.KeySize)
                return false;
            _ = new Ed25519PublicKeyParameters(bytes, 0);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool VerifyRaw(string publicKeyBase64, byte[] payload, byte[] signatureBytes)
    {
        try
        {
            var pubBytes = Convert.FromBase64String(publicKeyBase64.Trim());
            if (pubBytes.Length != Ed25519PublicKeyParameters.KeySize)
                return false;

            var publicKey = new Ed25519PublicKeyParameters(pubBytes, 0);
            var verifier = new Ed25519Signer();
            verifier.Init(false, publicKey);
            verifier.BlockUpdate(payload, 0, payload.Length);
            return verifier.VerifySignature(signatureBytes);
        }
        catch
        {
            return false;
        }
    }
}
