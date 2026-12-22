using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using OpenServerMonitor.Shared.Crypto;

namespace OpenServerMonitor.Agent.Services;

/// <summary>
/// Manages the agent's Ed25519 key pair on disk with restrictive OS permissions (0600 on Linux, ACL on Windows).
/// </summary>
public sealed class KeyStoreService(string dataDirectory)
{
    public string PrivateKeyPath => Path.Combine(dataDirectory, "agent_ed25519.key");
    public string PublicKeyPath => Path.Combine(dataDirectory, "agent_ed25519.pub");

    public bool KeysExist() => File.Exists(PrivateKeyPath) && File.Exists(PublicKeyPath);

    public Ed25519KeyPair InitializeOrLoad()
    {
        if (KeysExist())
        {
            return new Ed25519KeyPair(
                File.ReadAllText(PublicKeyPath).Trim(),
                File.ReadAllText(PrivateKeyPath).Trim());
        }

        return GenerateAndSave();
    }

    public Ed25519KeyPair RotateKey() => GenerateAndSave();

    public string ReadPublicKey()
    {
        if (!File.Exists(PublicKeyPath))
            throw new FileNotFoundException("Agent public key not found. Run 'openservermonitor-agent init' first.", PublicKeyPath);
        return File.ReadAllText(PublicKeyPath).Trim();
    }

    public string ReadPrivateKey()
    {
        if (!File.Exists(PrivateKeyPath))
            throw new FileNotFoundException("Agent private key not found. Run 'openservermonitor-agent init' first.", PrivateKeyPath);
        return File.ReadAllText(PrivateKeyPath).Trim();
    }

    private Ed25519KeyPair GenerateAndSave()
    {
        Directory.CreateDirectory(dataDirectory);
        var kp = Ed25519KeyHelper.GenerateKeyPair();

        File.WriteAllText(PrivateKeyPath, kp.PrivateKeyBase64 + Environment.NewLine);
        File.WriteAllText(PublicKeyPath, kp.PublicKeyBase64 + Environment.NewLine);

        RestrictPrivateKeyPermissions(PrivateKeyPath);
        return kp;
    }

    private static void RestrictPrivateKeyPermissions(string path)
    {
        try
        {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            else if (OperatingSystem.IsWindows())
            {
                RestrictWindowsAcl(path);
            }
        }
        catch
        {
            // Best-effort hardening.
        }
    }

    [SupportedOSPlatform("windows")]
    private static void RestrictWindowsAcl(string path)
    {
        var fi = new FileInfo(path);
        var security = fi.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            security.RemoveAccessRule(rule);
        }

        var currentUser = WindowsIdentity.GetCurrent().User;
        if (currentUser is not null)
            security.AddAccessRule(new FileSystemAccessRule(currentUser, FileSystemRights.FullControl, AccessControlType.Allow));

        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));

        var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        security.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, AccessControlType.Allow));

        fi.SetAccessControl(security);
    }
}
