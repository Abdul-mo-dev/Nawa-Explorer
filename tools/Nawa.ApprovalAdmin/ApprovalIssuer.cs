using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nawa.Licensing;

namespace Nawa.ApprovalAdmin;

public sealed record IssuedApproval(string Envelope, string LedgerEntry, string LicenseId, string MachineName, string Licensee, string? ExpiresAt);

/// <summary>Existing Nawa request (RSA PKCS#1) and license (RSA-PSS/SHA256, 32-byte salt) contracts.</summary>
public sealed class ApprovalIssuer
{
    public const int MaximumFileBytes = 32768;
    public ApprovalAuthority Authority { get; }
    private readonly TimeProvider clock;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public ApprovalIssuer(ApprovalAuthority authority, TimeProvider? clock = null)
    {
        authority.Validate();
        Authority = authority;
        this.clock = clock ?? TimeProvider.System;
    }

    public IssuedApproval Issue(string requestEnvelope, RSA privateKey, string licensee, DateTimeOffset? expiresAt = null, bool allowSoftware = false)
    {
        RequireMatchingKey(privateKey);
        var request = VerifyRequest(requestEnvelope, allowSoftware);
        if (string.IsNullOrWhiteSpace(licensee) || licensee.Length > 200)
            throw new ArgumentException("Provide --licensee (1–200 characters).", nameof(licensee));
        var now = clock.GetUtcNow();
        if (expiresAt is not null && expiresAt <= now)
            throw new ArgumentException("Expiry must be a future ISO date/time.", nameof(expiresAt));
        var payload = new JsonObject
        {
            ["schema"] = 1, ["product"] = "nawa", ["authorityId"] = Authority.AuthorityId,
            ["licenseId"] = Guid.NewGuid().ToString("D"), ["licensee"] = licensee.Trim(),
            ["deviceId"] = Text(request, "deviceId"), ["machineId"] = Text(request, "machineId"),
            ["provider"] = Text(request, "provider"), ["issuedAt"] = FormatDate(now),
            ["expiresAt"] = expiresAt is null ? null : FormatDate(expiresAt.Value)
        };
        var bytes = Utf8.GetBytes(payload.ToJsonString());
        // .NET RSA-PSS uses the hash-size salt: SHA256 => 32, matching authority.cjs.
        var signature = privateKey.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        var envelope = new JsonObject { ["payload"] = Convert.ToBase64String(bytes), ["signature"] = Convert.ToBase64String(signature) }.ToJsonString() + "\n";
        var ledger = (JsonObject)payload.DeepClone();
        ledger["machineName"] = Text(request, "machineName");
        return new(envelope, ledger.ToJsonString() + "\n", Text(payload, "licenseId"), Text(request, "machineName"), licensee.Trim(), expiresAt is null ? null : FormatDate(expiresAt.Value));
    }

    public JsonObject VerifyRequest(string envelopeText, bool allowSoftware = false)
    {
        var envelope = ParseObject(envelopeText);
        if (envelope.Count != 2 || !envelope.ContainsKey("payload") || !envelope.ContainsKey("signature")) throw InvalidRequest();
        var bytes = Base64(Text(envelope, "payload"));
        var signature = Base64(Text(envelope, "signature"));
        if (signature.Length != 256) throw InvalidRequest();
        var request = ParseObject(Utf8.GetString(bytes));
        if (request.Count != 9 || request["schema"]?.GetValue<int>() != 1 || Text(request, "product") != "nawa"
            || Text(request, "authorityId") != Authority.AuthorityId || !Hash(Text(request, "machineId"))
            || !Hash(Text(request, "deviceId")) || Text(request, "machineName").Length > 256
            || Text(request, "provider") is not ("tpm" or "software")
            || !DateTimeOffset.TryParse(Text(request, "createdAt"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _)
            || request["publicKey"] is not JsonObject publicKey || publicKey.Count != 2) throw InvalidRequest();
        var modulus = Text(publicKey, "modulus");
        var exponent = Text(publicKey, "exponent");
        if (Base64(modulus).Length != 256 || exponent != "AQAB"
            || ApprovalAuthority.Hash(modulus + "." + exponent) != Text(request, "deviceId")) throw InvalidRequest();
        using var device = RSA.Create();
        device.ImportParameters(new RSAParameters { Modulus = Base64(modulus), Exponent = Base64(exponent) });
        if (!device.VerifyData(bytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) throw InvalidRequest();
        if (Text(request, "provider") == "software" && !allowSoftware)
            throw new InvalidOperationException("This request uses a software key. Review the PC, then explicitly pass --allow-software to approve it.");
        return request;
    }

    public void RequireMatchingKey(RSA key)
    {
        var parameters = key.ExportParameters(false);
        if (key.KeySize != 3072 || Convert.ToBase64String(parameters.Modulus!) != Authority.Modulus
            || Convert.ToBase64String(parameters.Exponent!) != Authority.Exponent)
            throw new CryptographicException("The private key does not match the authority embedded in this Nawa build. The existing authority was preserved.");
    }

    public string CreateEncryptedBackup(RSA key, ReadOnlySpan<char> password)
    {
        RequireMatchingKey(key);
        if (password.Length < 16) throw new ArgumentException("Backup passwords must contain at least 16 characters.", nameof(password));
        return key.ExportEncryptedPkcs8PrivateKeyPem(password, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600000)) + "\n";
    }

    public RSA ReadEncryptedBackup(string pem, ReadOnlySpan<char> password)
    {
        if (Utf8.GetByteCount(pem) > MaximumFileBytes || !PemEncoding.TryFind(pem, out var fields)
            || pem[fields.Label] != "ENCRYPTED PRIVATE KEY"
            || !string.IsNullOrWhiteSpace(pem[..fields.Location.Start.Value])
            || !string.IsNullOrWhiteSpace(pem[fields.Location.End.Value..]))
            throw new InvalidDataException("Use one password-encrypted PKCS#8 PEM backup; unencrypted or combined key files are refused.");
        var key = RSA.Create();
        try
        {
            key.ImportFromEncryptedPem(pem, password);
            RequireMatchingKey(key);
            return key;
        }
        catch { key.Dispose(); throw; }
    }

    public DateTimeOffset? ParseExpiry(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        DateTimeOffset expiry;
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            expiry = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(1).AddMilliseconds(-1);
        else if (!Regex.IsMatch(text, @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant)
            || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out expiry))
            throw new ArgumentException("Use yyyy-MM-dd or an ISO timestamp with an explicit Z or UTC offset.", nameof(text));
        if (expiry <= clock.GetUtcNow()) throw new ArgumentException("Expiry must be in the future.", nameof(text));
        return expiry.ToUniversalTime();
    }

    public string PublicMetadata() => JsonSerializer.Serialize(new
    {
        schema = Authority.Schema, product = Authority.Product, modulus = Authority.Modulus,
        exponent = Authority.Exponent, authorityId = Authority.AuthorityId
    }) + "\n";

    public void VerifyPublicMetadata(string text)
    {
        var value = ParseObject(text);
        if (value.Count != 5 || value["schema"]?.GetValue<int>() != 1 || Text(value, "product") != Authority.Product
            || Text(value, "authorityId") != Authority.AuthorityId || Text(value, "modulus") != Authority.Modulus
            || Text(value, "exponent") != Authority.Exponent)
            throw new InvalidDataException("The administrator directory belongs to another authority. It was preserved.");
    }

    internal static JsonObject ParseObject(string text)
    {
        if (Utf8.GetByteCount(text) > MaximumFileBytes) throw new InvalidDataException("License/request file exceeds 32768 bytes.");
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 12 });
        RejectDuplicateNames(document.RootElement);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw InvalidRequest();
        return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { MaxDepth = 12 })!.AsObject();
    }

    private static void RejectDuplicateNames(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!seen.Add(property.Name)) throw new InvalidDataException("Duplicate JSON properties are refused.");
                RejectDuplicateNames(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var child in value.EnumerateArray()) RejectDuplicateNames(child);
    }

    private static byte[] Base64(string value)
    {
        if (value.Length > MaximumFileBytes * 2 || !Regex.IsMatch(value, "^[A-Za-z0-9+/]+={0,2}$", RegexOptions.CultureInvariant)) throw InvalidRequest();
        var bytes = Convert.FromBase64String(value);
        if (bytes.Length > MaximumFileBytes || Convert.ToBase64String(bytes) != value) throw InvalidRequest();
        return bytes;
    }
    private static bool Hash(string value) => Regex.IsMatch(value, "^[a-f0-9]{64}$", RegexOptions.CultureInvariant);
    private static string Text(JsonObject value, string property) => value[property]?.GetValue<string>() ?? throw InvalidRequest();
    private static string FormatDate(DateTimeOffset value) => value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    private static InvalidDataException InvalidRequest() => new("Invalid device request or proof of possession.");
}
