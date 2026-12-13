using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nawa.ApprovalAdmin;
using Nawa.Licensing;

namespace Nawa.Platform.Tests;

public sealed class ApprovalAdminTests : IClassFixture<AdminFixture>
{
    private readonly AdminFixture fixture;
    public ApprovalAdminTests(AdminFixture fixture) => this.fixture = fixture;

    [Fact]
    public void NativeIssuerProducesExistingVerifierCompatiblePssApprovals()
    {
        using var directory = new PlatformTestDirectory();
        using var device = fixture.Device();
        var service = fixture.Service(device, directory.Path);
        foreach (var expiry in new DateTimeOffset?[] { null, fixture.Now.AddDays(2) })
        {
            var result = fixture.Issuer.Issue(service.CreateRequest(), fixture.Key, "  Fixture / 日本語 العربية  ", expiry);
            var payload = service.Validate(result.Envelope);
            Assert.Equal("Fixture / 日本語 العربية", payload["licensee"]!.GetValue<string>());
            Assert.Equal(device.DeviceId, payload["deviceId"]!.GetValue<string>());
            Assert.Equal(result.LicenseId, payload["licenseId"]!.GetValue<string>());
            var envelope = JsonNode.Parse(result.Envelope)!;
            using var publicKey = fixture.Authority.CreatePublicKey();
            Assert.True(publicKey.VerifyData(Convert.FromBase64String(envelope["payload"]!.GetValue<string>()), Convert.FromBase64String(envelope["signature"]!.GetValue<string>()), HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
            Assert.False(publicKey.VerifyData(Convert.FromBase64String(envelope["payload"]!.GetValue<string>()), Convert.FromBase64String(envelope["signature"]!.GetValue<string>()), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            Assert.Equal(Environment.MachineName, JsonNode.Parse(result.LedgerEntry)!["machineName"]!.GetValue<string>());
        }
    }

    [Fact]
    public void NodeStyleUtf8PayloadIsVerifiedWithoutReserialization()
    {
        using var directory = new PlatformTestDirectory(); using var device = fixture.Device();
        var request = Payload(fixture.Service(device, directory.Path).CreateRequest());
        request["machineName"] = "PC 日本語 العربية";
        var raw = request.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var envelope = SignRequest(raw, device);
        Assert.Equal("PC 日本語 العربية", fixture.Issuer.VerifyRequest(envelope)["machineName"]!.GetValue<string>());
        var tampered = JsonNode.Parse(envelope)!.AsObject();
        request["machineName"] = "changed";
        tampered["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(request.ToJsonString()));
        Assert.Throws<InvalidDataException>(() => fixture.Issuer.VerifyRequest(tampered.ToJsonString()));
    }

    [Fact]
    public void SoftwareKeyRequiresExplicitChoiceAndWrongAuthoritiesNeverSign()
    {
        using var directory = new PlatformTestDirectory(); using var device = fixture.Device();
        var request = fixture.Service(device, directory.Path).CreateRequest(useSoftwareKey: true);
        Assert.Throws<InvalidOperationException>(() => fixture.Issuer.Issue(request, fixture.Key, "Fixture"));
        Assert.Equal("software", Payload(fixture.Issuer.Issue(request, fixture.Key, "Fixture", allowSoftware: true).Envelope)["provider"]!.GetValue<string>());
        using var other = RSA.Create(3072);
        Assert.Throws<CryptographicException>(() => fixture.Issuer.Issue(request, other, "Fixture", allowSoftware: true));
        var production = new ApprovalIssuer(ApprovalAuthority.LoadEmbedded());
        Assert.Throws<CryptographicException>(() => production.RequireMatchingKey(fixture.Key));
        Assert.Equal("256e8ffe589e53b487bde88c", production.Authority.AuthorityId);
    }

    [Theory]
    [InlineData("authorityId", "different")]
    [InlineData("machineId", "not-a-hash")]
    [InlineData("deviceId", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("provider", "other")]
    [InlineData("createdAt", "not-a-date")]
    public void MalformedSignedRequestsAreStillRejected(string field, string value)
    {
        using var directory = new PlatformTestDirectory(); using var device = fixture.Device();
        var payload = Payload(fixture.Service(device, directory.Path).CreateRequest()); payload[field] = value;
        Assert.Throws<InvalidDataException>(() => fixture.Issuer.VerifyRequest(SignRequest(payload.ToJsonString(), device)));
    }

    [Fact]
    public void RejectsDuplicatePropertiesOversizedFilesAndAlgorithmSubstitution()
    {
        using var directory = new PlatformTestDirectory(); using var device = fixture.Device();
        var raw = fixture.Service(device, directory.Path).CreateRequest();
        var envelope = JsonNode.Parse(raw)!.AsObject(); envelope["algorithm"] = "none";
        Assert.Throws<InvalidDataException>(() => fixture.Issuer.VerifyRequest(envelope.ToJsonString()));
        var payload = Payload(raw).ToJsonString();
        payload = payload.Replace("\"publicKey\":{", "\"publicKey\":{\"exponent\":\"AQAB\",", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => fixture.Issuer.VerifyRequest(SignRequest(payload, device)));
        Assert.Throws<InvalidDataException>(() => fixture.Issuer.VerifyRequest(new string(' ', 32769)));
    }

    [Fact]
    public void ExpiryAndLabelsFollowOriginalAdminPolicy()
    {
        Assert.Equal(new DateTimeOffset(2027, 12, 31, 23, 59, 59, 999, TimeSpan.Zero), fixture.Issuer.ParseExpiry("2027-12-31"));
        Assert.Equal(new DateTimeOffset(2027, 12, 31, 0, 0, 0, TimeSpan.Zero), fixture.Issuer.ParseExpiry("2027-12-31T09:00:00+09:00"));
        Assert.Throws<ArgumentException>(() => fixture.Issuer.ParseExpiry("2027-12-31T12:00:00"));
        Assert.Throws<ArgumentException>(() => fixture.Issuer.ParseExpiry("2020-01-01"));
        using var directory = new PlatformTestDirectory(); using var device = fixture.Device();
        var request = fixture.Service(device, directory.Path).CreateRequest();
        Assert.Throws<ArgumentException>(() => fixture.Issuer.Issue(request, fixture.Key, " "));
        Assert.Throws<ArgumentException>(() => fixture.Issuer.Issue(request, fixture.Key, new string('x', 201)));
        Assert.Throws<ArgumentException>(() => fixture.Issuer.Issue(request, fixture.Key, "Fixture", fixture.Now));
    }

    [Fact]
    public void EncryptedPkcs8BackupInteroperatesAndNeverAcceptsAnotherAuthority()
    {
        const string password = "synthetic fixture password only";
        var backup = fixture.Issuer.CreateEncryptedBackup(fixture.Key, password);
        Assert.Contains("BEGIN ENCRYPTED PRIVATE KEY", backup);
        using var roundtrip = RSA.Create(); roundtrip.ImportFromEncryptedPem(backup, password);
        fixture.Issuer.RequireMatchingKey(roundtrip);
        // Original Node/OpenSSL exports PBES2 encrypted PKCS#8; both supported
        // PBKDF2 PRFs are imported without depending on any Node process.
        foreach (var hash in new[] { HashAlgorithmName.SHA1, HashAlgorithmName.SHA256 })
        {
            var old = fixture.Key.ExportEncryptedPkcs8PrivateKeyPem(password, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, hash, 2048));
            using var imported = fixture.Issuer.ReadEncryptedBackup(old, password); fixture.Issuer.RequireMatchingKey(imported);
        }
        Assert.Throws<CryptographicException>(() => fixture.Issuer.ReadEncryptedBackup(backup, "incorrect password"));
        Assert.Throws<InvalidDataException>(() => fixture.Issuer.ReadEncryptedBackup(fixture.Key.ExportPkcs8PrivateKeyPem(), password));
        using var other = RSA.Create(3072);
        var otherPem = other.ExportEncryptedPkcs8PrivateKeyPem(password, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 2048));
        Assert.Throws<CryptographicException>(() => fixture.Issuer.ReadEncryptedBackup(otherPem, password));
        Assert.Throws<ArgumentException>(() => fixture.Issuer.CreateEncryptedBackup(fixture.Key, "short"));
    }

    [Fact]
    public void RestoreReusesExistingFormatAndNeverOverwritesKeyOrLicense()
    {
        using var directory = new PlatformTestDirectory(); using var device = fixture.Device(); using var protector = new TestProtection();
        var store = Store(directory.Path, protector);
        var pem = Path.Combine(directory.Path, "fixture-backup.pem");
        File.WriteAllText(pem, fixture.Issuer.CreateEncryptedBackup(fixture.Key, "synthetic fixture password only"));
        store.Restore(pem, "synthetic fixture password only");
        var original = File.ReadAllBytes(Path.Combine(store.DirectoryPath, "issuer-private.dpapi"));
        Assert.True(protector.DirectoryProtected);
        Assert.All(protector.LastPlain!, value => Assert.Equal(0, value));
        using (var loaded = store.OpenExistingKey()) fixture.Issuer.RequireMatchingKey(loaded);
        Assert.All(protector.LastDecrypted!, value => Assert.Equal(0, value));
        Assert.Throws<IOException>(() => store.Restore(pem, "synthetic fixture password only"));
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(store.DirectoryPath, "issuer-private.dpapi")));
        var request = Path.Combine(directory.Path, "synthetic.nawa-request"); File.WriteAllText(request, fixture.Service(device, directory.Path).CreateRequest());
        var output = Path.Combine(directory.Path, "synthetic.nawa-license");
        var issued = store.Issue(request, output, "Synthetic fixture only", null, false);
        Assert.Equal(issued.Envelope, File.ReadAllText(output));
        Assert.Single(store.List());
        Assert.Throws<IOException>(() => store.Issue(request, output, "duplicate", null, false));
        Assert.Single(store.List());
        Assert.Equal(issued.Envelope, File.ReadAllText(output));
        fixture.Service(device, directory.Path).Validate(issued.Envelope);
    }

    [Fact]
    public void InvalidRestoreAndForbiddenLocationsDoNotMutateStore()
    {
        using var directory = new PlatformTestDirectory(); using var protector = new TestProtection();
        var store = Store(directory.Path, protector);
        var bad = Path.Combine(directory.Path, "bad.pem"); File.WriteAllText(bad, fixture.Key.ExportPkcs8PrivateKeyPem());
        Assert.Throws<InvalidDataException>(() => store.Restore(bad, "synthetic fixture password only"));
        Assert.False(Directory.Exists(store.DirectoryPath));
        var forbidden = Path.Combine(directory.Path, "distribution"); Directory.CreateDirectory(forbidden);
        Assert.Throws<UnauthorizedAccessException>(() => new AdminKeyStore(fixture.Issuer, Path.Combine(forbidden, "keys"), protector, [forbidden]));
        var backup = Path.Combine(directory.Path, "backup.pem"); File.WriteAllText(backup, fixture.Issuer.CreateEncryptedBackup(fixture.Key, "synthetic fixture password only"));
        Directory.CreateDirectory(store.DirectoryPath); File.WriteAllText(Path.Combine(store.DirectoryPath, "unrelated.txt"), "preserve");
        Assert.Throws<IOException>(() => store.Restore(backup, "synthetic fixture password only"));
        Assert.False(protector.DirectoryProtected);
        Assert.Equal("preserve", File.ReadAllText(Path.Combine(store.DirectoryPath, "unrelated.txt")));
    }

    private AdminKeyStore Store(string root, TestProtection protector) => new(fixture.Issuer, Path.Combine(root, "admin-keys"), protector, [Path.Combine(root, "distribution")]);
    private static JsonObject Payload(string envelope) => JsonNode.Parse(Convert.FromBase64String(JsonNode.Parse(envelope)!["payload"]!.GetValue<string>()))!.AsObject();
    private static string SignRequest(string raw, ApprovalTestIdentity identity)
    {
        using var device = identity.OpenKey("synthetic", "tpm", create: false); var bytes = Encoding.UTF8.GetBytes(raw);
        return new JsonObject { ["payload"] = Convert.ToBase64String(bytes), ["signature"] = Convert.ToBase64String(device.Rsa.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) }.ToJsonString();
    }

    private sealed class TestProtection : IAdminKeyProtection, IDisposable
    {
        private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
        public bool DirectoryProtected { get; private set; }
        public byte[]? LastPlain { get; private set; }
        public byte[]? LastDecrypted { get; private set; }
        public byte[] Protect(byte[] privateKey)
        {
            LastPlain = privateKey;
            var output = new byte[28 + privateKey.Length]; RandomNumberGenerator.Fill(output.AsSpan(0, 12));
            using var aes = new AesGcm(key, 16); aes.Encrypt(output.AsSpan(0, 12), privateKey, output.AsSpan(28), output.AsSpan(12, 16)); return output;
        }
        public byte[] Unprotect(byte[] encryptedKey)
        {
            var output = new byte[encryptedKey.Length - 28]; using var aes = new AesGcm(key, 16);
            aes.Decrypt(encryptedKey.AsSpan(0, 12), encryptedKey.AsSpan(28), encryptedKey.AsSpan(12, 16), output); LastDecrypted = output; return output;
        }
        public void ProtectDirectory(string directory) => DirectoryProtected = true;
        public void Dispose() => CryptographicOperations.ZeroMemory(key);
    }
}

public sealed class AdminFixture : IDisposable
{
    public RSA Key { get; } = RSA.Create(3072);
    public ApprovalAuthority Authority { get; }
    public ApprovalIssuer Issuer { get; }
    public DateTimeOffset Now { get; } = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    public AdminFixture()
    {
        var values = Key.ExportParameters(false); var modulus = Convert.ToBase64String(values.Modulus!); var exponent = Convert.ToBase64String(values.Exponent!);
        Authority = new(1, "nawa", modulus, exponent, ApprovalAuthority.Hash(modulus + "." + exponent)[..24]);
        Issuer = new(Authority, new FixedClock(Now));
    }
    public ApprovalTestIdentity Device() => new() { Machine = new string('a', 64) };
    public OfflineApprovalService Service(ApprovalTestIdentity device, string directory) => new(Authority, device, directory, new FixedClock(Now));
    public void Dispose() => Key.Dispose();
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
}
