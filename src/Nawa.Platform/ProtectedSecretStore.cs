using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nawa.Core.Contracts;
using Nawa.Core.Storage;

namespace Nawa.Platform;

/// <summary>Windows DPAPI, or a password-derived AES-GCM vault on other operating systems.</summary>
public sealed class ProtectedSecretStore : ISecretStore, IDisposable
{
    private readonly AtomicJsonStore store;
    private readonly byte[]? key;
    private volatile bool disposed;
    private readonly object cryptography = new();
    private ProtectedSecretStore(string directory, byte[]? key)
    { store = new(Path.Combine(directory, "credentials.enc.json")); this.key = key; }

    public static bool NeedsPassphrase => !OperatingSystem.IsWindows();
    public static bool HasVault(string directory) => File.Exists(Path.Combine(directory, "vault.json"));

    public static async Task<ProtectedSecretStore> OpenAsync(string directory, string? passphrase = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(directory);
        if (OperatingSystem.IsWindows()) return new(directory, null);
        if (string.IsNullOrEmpty(passphrase)) throw new CryptographicException("Enter the password for this profile's credential vault.");
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var metadataPath = Path.Combine(directory, "vault.json");
        byte[] salt;
        JsonObject? metadata = null;
        if (File.Exists(metadataPath))
        {
            metadata = JsonNode.Parse(await File.ReadAllTextAsync(metadataPath, ct))?.AsObject() ?? throw new InvalidDataException("The credential vault header is invalid.");
            if (metadata["schema"]?.GetValue<int>() != 1 || metadata["iterations"]?.GetValue<int>() != 600000) throw new InvalidDataException("Unsupported credential vault version.");
            salt = Convert.FromBase64String(metadata["salt"]!.GetValue<string>());
            if (salt.Length != 16) throw new InvalidDataException("The credential vault salt is invalid.");
        }
        else
        {
            if (File.Exists(Path.Combine(directory,"credentials.enc.json"))) throw new InvalidDataException("The credential vault header is missing. Restore vault.json from this profile's backup; existing encrypted credentials have been preserved.");
            if (passphrase.Length < 12) throw new ArgumentException("Use at least 12 characters for a new credential vault password.");
            salt = RandomNumberGenerator.GetBytes(16);
        }
        var derived = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, 600000, HashAlgorithmName.SHA256, 32);
        try
        {
            if (metadata is not null)
            {
                if (metadata["check"] is not JsonObject checkRecord) throw new InvalidDataException("The credential vault check is missing.");
                string check;
                try { check = Decrypt(derived, "vault-check", checkRecord); }
                catch (CryptographicException error) { throw new CryptographicException("The vault password is incorrect or its header has been damaged.",error); }
                if (check != "Nawa credential vault v1") throw new CryptographicException("Incorrect vault password.");
            }
            else
            {
                metadata = new() { ["schema"] = 1, ["iterations"] = 600000, ["salt"] = Convert.ToBase64String(salt), ["check"] = Encrypt(derived, "vault-check", "Nawa credential vault v1") };
                var temporary = metadataPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
                    {
                        File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                        await stream.WriteAsync(Encoding.UTF8.GetBytes(metadata.ToJsonString()), ct);
                        await stream.FlushAsync(ct); stream.Flush(true);
                    }
                    ct.ThrowIfCancellationRequested(); File.Move(temporary,metadataPath,overwrite:false);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            return new(directory, derived);
        }
        catch { CryptographicOperations.ZeroMemory(derived); throw; }
    }

    public async Task<string?> GetAsync(string name, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateName(name);
        var data = await store.ReadAsync(ct);
        if (!data.TryGetPropertyValue(name,out var record)) return null;
        if (record is not JsonObject value) throw new InvalidDataException("The protected credential record is damaged.");
        if (OperatingSystem.IsWindows())
        {
            if (value["scheme"]?.GetValue<string>() != "dpapi-user-v1") throw new CryptographicException("Unsupported credential protection scheme.");
            var plain = ProtectedData.Unprotect(Binary(value,"data"), NameEntropy(name), DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(plain); } finally { CryptographicOperations.ZeroMemory(plain); }
        }
        if (value["scheme"]?.GetValue<string>() != "aes-gcm-v1") throw new CryptographicException("Unsupported credential protection scheme.");
        lock (cryptography) { ObjectDisposedException.ThrowIf(disposed,this); return Decrypt(key!, name, value); }
    }

    public async Task SetAsync(string name, string value, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateName(name); ArgumentNullException.ThrowIfNull(value);
        JsonObject encrypted;
        if (OperatingSystem.IsWindows())
        {
            var plain = Encoding.UTF8.GetBytes(value);
            try { encrypted = new() { ["scheme"] = "dpapi-user-v1", ["data"] = Convert.ToBase64String(ProtectedData.Protect(plain, NameEntropy(name), DataProtectionScope.CurrentUser)) }; }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        else { lock (cryptography) { ObjectDisposedException.ThrowIf(disposed,this); encrypted = Encrypt(key!, name, value); } encrypted["scheme"] = "aes-gcm-v1"; }
        await store.UpdateAsync(data => { data[name] = encrypted; return data; }, ct);
    }

    public async Task RemoveAsync(string name, CancellationToken ct = default)
    { ObjectDisposedException.ThrowIf(disposed, this); ValidateName(name); await store.UpdateAsync(data => { data.Remove(name); return data; }, ct); }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 1024 || name.Contains('\0')) throw new ArgumentException("A valid credential name is required.",nameof(name));
    }
    private static byte[] NameEntropy(string name) => Encoding.UTF8.GetBytes("Nawa.Standalone.Credentials.v1\n" + name);
    private static byte[] Binary(JsonObject value,string field)
    {
        if (value[field] is not JsonValue item || !item.TryGetValue<string>(out var text)) throw new CryptographicException("The encrypted credential is missing a required field.");
        try { return Convert.FromBase64String(text); }
        catch (FormatException error) { throw new CryptographicException("The encrypted credential contains an invalid encoding.",error); }
    }

    private static JsonObject Encrypt(byte[] key, string name, string value)
    {
        var plain = Encoding.UTF8.GetBytes(value); var nonce = RandomNumberGenerator.GetBytes(12); var ciphertext = new byte[plain.Length]; var tag = new byte[16];
        try
        {
            using var cipher = new AesGcm(key, 16); cipher.Encrypt(nonce, plain, ciphertext, tag, Encoding.UTF8.GetBytes(name));
            return new() { ["nonce"] = Convert.ToBase64String(nonce), ["ciphertext"] = Convert.ToBase64String(ciphertext), ["tag"] = Convert.ToBase64String(tag) };
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
    private static string Decrypt(byte[] key, string name, JsonObject value)
    {
        var ciphertext = Binary(value,"ciphertext"); var plain = new byte[ciphertext.Length];
        try
        {
            using var cipher = new AesGcm(key, 16); cipher.Decrypt(Binary(value,"nonce"), ciphertext, Binary(value,"tag"), plain, Encoding.UTF8.GetBytes(name));
            return Encoding.UTF8.GetString(plain);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
    public void Dispose() { lock (cryptography) { if (disposed) return; disposed = true; if (key is not null) CryptographicOperations.ZeroMemory(key); } }
}
