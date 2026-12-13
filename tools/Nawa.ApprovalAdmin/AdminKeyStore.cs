using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Nawa.ApprovalAdmin;

public interface IAdminKeyProtection
{
    byte[] Protect(byte[] privateKey);
    byte[] Unprotect(byte[] encryptedKey);
    void ProtectDirectory(string directory);
}

[SupportedOSPlatform("windows")]
public sealed class WindowsAdminKeyProtection : IAdminKeyProtection
{
    // Null entropy and current-user scope are intentional: this opens the
    // original tools/licensing/admin.cjs issuer-private.dpapi without migration.
    public byte[] Protect(byte[] privateKey) => ProtectedData.Protect(privateKey, null, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] encryptedKey) => ProtectedData.Unprotect(encryptedKey, null, DataProtectionScope.CurrentUser);
    public void ProtectDirectory(string directory)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new UnauthorizedAccessException("Windows account SID is unavailable.");
        var security = new DirectorySecurity();
        security.SetOwner(owner);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(directory).SetAccessControl(security);
    }
}

/// <summary>Administrator-only store. Never initializes or changes a trusted authority.</summary>
public sealed class AdminKeyStore
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly ApprovalIssuer issuer;
    private readonly IAdminKeyProtection protection;
    private readonly string[] forbiddenRoots;
    public string DirectoryPath { get; }
    private string KeyPath => Path.Combine(DirectoryPath, "issuer-private.dpapi");
    private string PublicPath => Path.Combine(DirectoryPath, "issuer-public.json");
    private string LedgerPath => Path.Combine(DirectoryPath, "issued.jsonl");

    public AdminKeyStore(ApprovalIssuer issuer, string directory, IAdminKeyProtection protection, IEnumerable<string> forbiddenRoots)
    {
        this.issuer = issuer;
        this.protection = protection;
        this.forbiddenRoots = forbiddenRoots.Select(Path.GetFullPath).ToArray();
        DirectoryPath = PrivateLocation(directory);
    }

    public RSA OpenExistingKey()
    {
        RequireStore();
        if (File.Exists(PublicPath)) issuer.VerifyPublicMetadata(ReadText(PublicPath));
        var encrypted = ReadBytes(KeyPath);
        var plain = protection.Unprotect(encrypted);
        var key = RSA.Create();
        try
        {
            key.ImportPkcs8PrivateKey(plain, out var consumed);
            if (consumed != plain.Length) throw new CryptographicException("The stored PKCS#8 key contains trailing data.");
            issuer.RequireMatchingKey(key);
            return key;
        }
        catch { key.Dispose(); throw; }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public IssuedApproval Issue(string requestPath, string outputPath, string licensee, DateTimeOffset? expiresAt, bool allowSoftware, Action<string>? warning = null)
    {
        RequireStore();
        outputPath = NewOutput(outputPath, ".nawa-license");
        using var locked = Lock();
        using var key = OpenExistingKey();
        var result = issuer.Issue(ReadText(requestPath), key, licensee, expiresAt, allowSoftware);
        WriteNew(outputPath, Utf8.GetBytes(result.Envelope));
        try
        {
            NoLinks(LedgerPath);
            using var stream = new FileStream(LedgerPath, FileMode.Append, FileAccess.Write, FileShare.None);
            stream.Write(Utf8.GetBytes(result.LedgerEntry));
            stream.Flush(flushToDisk: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The signed file already exists. Do not tell an administrator to
            // repeat issuance merely because the separate receipt failed.
            warning?.Invoke("The license was written, but the issuance ledger could not be updated. Preserve the license; do not repeat issuance just to save the ledger. " + error.Message);
        }
        return result;
    }

    public IReadOnlyList<string> List()
    {
        RequireStore();
        using var locked = Lock();
        if (File.Exists(PublicPath)) issuer.VerifyPublicMetadata(ReadText(PublicPath));
        if (!File.Exists(LedgerPath)) return [];
        NoLinks(LedgerPath);
        using var stream = new FileStream(LedgerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > 16 * 1024 * 1024) throw new InvalidDataException("The ledger is larger than 16 MiB. Archive a copy before using this bounded viewer.");
        using var reader = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: false);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0) continue;
            lines.Add(ApprovalIssuer.ParseObject(line).ToJsonString());
        }
        return lines;
    }

    public void Backup(string outputPath, ReadOnlySpan<char> password)
    {
        RequireStore();
        outputPath = NewOutput(PrivateLocation(outputPath), ".pem");
        using var locked = Lock();
        using var key = OpenExistingKey();
        WriteNew(outputPath, Utf8.GetBytes(issuer.CreateEncryptedBackup(key, password)));
    }

    public void Restore(string inputPath, ReadOnlySpan<char> password)
    {
        inputPath = PrivateLocation(inputPath);
        if (File.Exists(KeyPath) || Directory.Exists(KeyPath)) throw new IOException("An approval key already exists and was preserved. Restore only into an empty administrator key store.");
        using var key = issuer.ReadEncryptedBackup(ReadText(inputPath), password);
        if (File.Exists(PublicPath)) issuer.VerifyPublicMetadata(ReadText(PublicPath));
        if (Directory.Exists(DirectoryPath))
        {
            var allowed = new HashSet<string>(["issuer-public.json", "issued.jsonl", ".authority.lock"], StringComparer.OrdinalIgnoreCase);
            if (Directory.EnumerateFileSystemEntries(DirectoryPath).Any(path => Directory.Exists(path) || !allowed.Contains(Path.GetFileName(path))))
                throw new IOException("Restore requires an empty administrator folder or its existing public metadata/ledger. Unrelated contents and permissions were preserved.");
        }
        Directory.CreateDirectory(DirectoryPath);
        protection.ProtectDirectory(DirectoryPath);
        using var locked = Lock();
        if (File.Exists(KeyPath) || Directory.Exists(KeyPath)) throw new IOException("An approval key already exists and was preserved.");
        var plain = key.ExportPkcs8PrivateKey();
        byte[] encrypted;
        try { encrypted = protection.Protect(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        // Public metadata is safe to retain if writing the private key fails;
        // it can never redirect trust, which is embedded in Nawa.Licensing.
        if (!File.Exists(PublicPath)) WriteNew(PublicPath, Utf8.GetBytes(issuer.PublicMetadata()));
        else issuer.VerifyPublicMetadata(ReadText(PublicPath));
        WriteNew(KeyPath, encrypted);
    }

    private void RequireStore()
    {
        PrivateLocation(DirectoryPath);
        NoLinks(KeyPath);
        if (!File.Exists(KeyPath)) throw new FileNotFoundException("No existing approval key was found. Use the original administrator Windows account or restore its matching encrypted PEM backup. This utility never creates a new authority.", KeyPath);
    }

    private FileStream Lock()
    {
        var path = Path.Combine(DirectoryPath, ".authority.lock");
        NoLinks(path);
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new IOException("Another administrator operation is using this key store, or its lock cannot be opened.", error); }
    }

    private string PrivateLocation(string path)
    {
        path = Path.GetFullPath(path);
        NoLinks(path);
        foreach (var root in forbiddenRoots)
            if (Within(path, root)) throw new UnauthorizedAccessException("Private keys and their backups must remain outside the project and distribution folders.");
        // Also reject a different checkout, even if invoked from a published tool.
        for (var current = new DirectoryInfo(Directory.Exists(path) ? path : Path.GetDirectoryName(path)!); current is not null; current = current.Parent)
            if (File.Exists(Path.Combine(current.FullName, "Nawa.slnx")) || Directory.Exists(Path.Combine(current.FullName, ".git")) || File.Exists(Path.Combine(current.FullName, ".git")))
                throw new UnauthorizedAccessException("Private keys and their backups must remain outside source repositories.");
        return path;
    }

    private static bool Within(string path, string root)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative == "." || (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }

    internal static string NewOutput(string path, string extension)
    {
        path = Path.GetFullPath(path);
        NoLinks(path);
        if (!string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Output must use " + extension + ".");
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Output already exists and was preserved. Choose a new destination.");
        if (!Directory.Exists(Path.GetDirectoryName(path))) throw new DirectoryNotFoundException("The output folder must already exist.");
        return path;
    }

    internal static string ReadText(string path) => Utf8.GetString(ReadBytes(path));
    private static byte[] ReadBytes(string path)
    {
        NoLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > ApprovalIssuer.MaximumFileBytes) throw new InvalidDataException("License/request/key file exceeds 32768 bytes.");
        using var memory = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            if (memory.Length + read > ApprovalIssuer.MaximumFileBytes) throw new InvalidDataException("License/request/key file exceeds 32768 bytes.");
            memory.Write(buffer, 0, read);
        }
        return memory.ToArray();
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        NoLinks(path);
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, ".nawa-approval-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            NoLinks(path);
            File.Move(temporary, path, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void NoLinks(string path)
    {
        path = Path.GetFullPath(path);
        var current = new FileInfo(path) as FileSystemInfo;
        while (current is not null)
        {
            if (current.LinkTarget is not null || (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0))
                throw new UnauthorizedAccessException("Linked or redirected administrator paths are refused.");
            current = Directory.GetParent(current.FullName);
        }
    }
}
