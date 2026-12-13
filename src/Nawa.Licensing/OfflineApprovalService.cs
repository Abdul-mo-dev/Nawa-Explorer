using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nawa.Licensing;

/// <summary>Uses Nawa's existing signed approval format and non-exportable device keys without a helper process.</summary>
public sealed class OfflineApprovalService(ApprovalAuthority authority, IDeviceIdentity identity, string licenseDirectory, TimeProvider? clock = null)
{
    private const int Limit = 32768;
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private string LicensePath => Path.Combine(licenseDirectory, "activation.nawa-license");

    public ApprovalStatus Status()
    {
        try
        {
            var payload = Validate(ReadLimited(LicensePath));
            return new(true, "This PC is approved.", Required(payload, "licensee"), Required(payload, "licenseId"), payload["expiresAt"] is null ? null : Date(Required(payload, "expiresAt")));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException or ArgumentException or InvalidOperationException or JsonException or FormatException)
        { return new(false, error.Message); }
    }

    public string CreateRequest(bool useSoftwareKey = false)
    {
        authority.Validate();
        var provider = useSoftwareKey ? "software" : "tpm";
        using var key = identity.OpenKey(authority.AuthorityId, provider, create: true);
        if (!key.IsNonExportable) throw new CryptographicException("Device keys must be non-exportable.");
        var publicKey = PublicKey(key.Rsa);
        var payload = new JsonObject
        {
            ["schema"] = 1, ["product"] = "nawa", ["authorityId"] = authority.AuthorityId,
            ["deviceId"] = DeviceId(publicKey), ["machineId"] = identity.MachineId(),
            ["machineName"] = Environment.MachineName, ["provider"] = provider, ["publicKey"] = publicKey,
            ["createdAt"] = time.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
        };
        var bytes = Encoding.UTF8.GetBytes(payload.ToJsonString());
        return new JsonObject { ["payload"] = Convert.ToBase64String(bytes), ["signature"] = Convert.ToBase64String(key.Rsa.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) }.ToJsonString();
    }

    public void ExportRequest(string path, bool useSoftwareKey = false) => WriteNew(path, CreateRequest(useSoftwareKey));

    public void Import(string path)
    {
        var content = ReadLimited(path);
        Validate(content);
        Directory.CreateDirectory(licenseDirectory);
        var temporary = Path.Combine(licenseDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            WriteNew(temporary, content);
            File.Move(temporary, LicensePath, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public JsonObject Validate(string content)
    {
        authority.Validate();
        if (Encoding.UTF8.GetByteCount(content) > Limit) throw new InvalidDataException("Approval file exceeds the size limit.");
        var envelope = Object(content);
        if (envelope.Count != 2 || !envelope.ContainsKey("payload") || !envelope.ContainsKey("signature")) throw Invalid();
        var bytes = Convert.FromBase64String(Required(envelope, "payload"));
        var signature = Convert.FromBase64String(Required(envelope, "signature"));
        if (bytes.Length > Limit) throw Invalid();
        using var issuer = authority.CreatePublicKey();
        if (!issuer.VerifyData(bytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)) throw Invalid();
        var payload = Object(new UTF8Encoding(false, true).GetString(bytes));
        if (payload.Count != 10 || payload["schema"]?.GetValue<int>() != 1 || Required(payload, "product") != "nawa"
            || Required(payload, "authorityId") != authority.AuthorityId || Required(payload, "licensee").Length is < 1 or > 200
            || !Guid.TryParseExact(Required(payload, "licenseId"), "D", out _)) throw Invalid();
        var issued = Date(Required(payload, "issuedAt"));
        if (issued > time.GetUtcNow().AddMinutes(5)) throw new InvalidOperationException("The approval issue date is in the future. Check this PC's clock.");
        if (!payload.ContainsKey("expiresAt")) throw Invalid();
        if (payload["expiresAt"] is not null)
        {
            var expires = Date(Required(payload, "expiresAt"));
            if (expires <= issued || expires <= time.GetUtcNow()) throw new InvalidOperationException("The approval has expired. Ask your administrator for a replacement.");
        }
        if (Required(payload, "machineId") != identity.MachineId()) throw WrongDevice();
        var provider = Required(payload, "provider");
        if (provider is not ("tpm" or "software")) throw Invalid();
        using var device = identity.OpenKey(authority.AuthorityId, provider, create: false);
        if (!device.IsNonExportable || DeviceId(PublicKey(device.Rsa)) != Required(payload, "deviceId")) throw WrongDevice();
        var challenge = RandomNumberGenerator.GetBytes(32);
        var proof = device.Rsa.SignData(challenge, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var verifier = RSA.Create();
        verifier.ImportParameters(device.Rsa.ExportParameters(false));
        if (!verifier.VerifyData(challenge, proof, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) throw WrongDevice();
        return payload;
    }

    private static JsonObject PublicKey(RSA key)
    {
        var parameters = key.ExportParameters(false);
        return new() { ["modulus"] = Convert.ToBase64String(parameters.Modulus!), ["exponent"] = Convert.ToBase64String(parameters.Exponent!) };
    }
    private static string DeviceId(JsonObject value) => ApprovalAuthority.Hash(Required(value, "modulus") + "." + Required(value, "exponent"));
    private static string Required(JsonObject value, string name) => value[name]?.GetValue<string>() ?? throw Invalid();
    private static DateTimeOffset Date(string value) => DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : throw Invalid();
    private static InvalidDataException Invalid() => new("The approval is invalid or was signed by another authority.");
    private static CryptographicException WrongDevice() => new("This approval belongs to another PC or Windows account. Export a new device request.");
    private static JsonObject Object(string content)
    {
        using var doc = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = 12 });
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw Invalid();
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (doc.RootElement.EnumerateObject().Any(item => !names.Add(item.Name))) throw Invalid();
        return JsonNode.Parse(content, documentOptions: new JsonDocumentOptions { MaxDepth = 12 })!.AsObject();
    }
    private static string ReadLimited(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("No valid approval is installed for this PC and Windows account.");
        if (new FileInfo(path).Length > Limit) throw Invalid();
        return File.ReadAllText(path, new UTF8Encoding(false, true));
    }
    private static void WriteNew(string path, string content)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(Encoding.UTF8.GetBytes(content));
        stream.Flush(flushToDisk: true);
    }
}
