using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nawa.Licensing;

namespace Nawa.Platform.Tests;

public sealed class OfflineApprovalTests : IClassFixture<ApprovalFixture>
{
    private readonly ApprovalFixture fixture;
    public OfflineApprovalTests(ApprovalFixture fixture) => this.fixture = fixture;

    [Fact]
    public void EmbeddedAuthorityRetainsTheExistingNawaIdentity()
    {
        var authority = ApprovalAuthority.LoadEmbedded();
        Assert.Equal("256e8ffe589e53b487bde88c",authority.AuthorityId); Assert.Equal("nawa",authority.Product);
        Assert.Equal(384,Convert.FromBase64String(authority.Modulus).Length); Assert.Equal("AQAB",authority.Exponent);
        using var key = authority.CreatePublicKey(); Assert.Equal(3072,key.KeySize);
        Assert.Throws<InvalidDataException>(() => (authority with { AuthorityId = "another-authority" }).Validate());
    }

    [Fact]
    public void DeviceRequestContainsVerifiableProofAndNeverSilentlyChangesKeyProvider()
    {
        using var directory = new PlatformTestDirectory(); using var device = new ApprovalTestIdentity();
        var service = fixture.Service(device,directory.Path); var envelope = JsonNode.Parse(service.CreateRequest())!.AsObject();
        var bytes = Convert.FromBase64String(envelope["payload"]!.GetValue<string>()); var request = JsonNode.Parse(bytes)!.AsObject();
        Assert.Equal("tpm",request["provider"]!.GetValue<string>()); Assert.Equal(fixture.Authority.AuthorityId,request["authorityId"]!.GetValue<string>());
        Assert.Equal(device.MachineId(),request["machineId"]!.GetValue<string>()); Assert.Equal(device.DeviceId,request["deviceId"]!.GetValue<string>());
        using var publicKey = RSA.Create(); publicKey.ImportParameters(new RSAParameters { Modulus = Convert.FromBase64String(request["publicKey"]!["modulus"]!.GetValue<string>()),Exponent = Convert.FromBase64String(request["publicKey"]!["exponent"]!.GetValue<string>()) });
        Assert.True(publicKey.VerifyData(bytes,Convert.FromBase64String(envelope["signature"]!.GetValue<string>()),HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1));
        device.TpmUnavailable = true; Assert.Throws<CryptographicException>(() => service.CreateRequest());
        var software = JsonNode.Parse(Convert.FromBase64String(JsonNode.Parse(service.CreateRequest(true))!["payload"]!.GetValue<string>()))!;
        Assert.Equal("software",software["provider"]!.GetValue<string>());
        device.NonExportable = false; Assert.Throws<CryptographicException>(() => service.CreateRequest(true));
    }

    [Fact]
    public void SignedApprovalRequiresAuthorityDeviceAndPrivateKeyPossession()
    {
        using var directory = new PlatformTestDirectory(); using var device = new ApprovalTestIdentity(); var service = fixture.Service(device,directory.Path);
        var signed = fixture.Sign(fixture.Payload(device)); Assert.Equal("Fixture user",service.Validate(signed)["licensee"]!.GetValue<string>());
        device.PrivateKeyAvailable = false; Assert.ThrowsAny<CryptographicException>(() => service.Validate(signed)); device.PrivateKeyAvailable = true;
        device.NonExportable = false; Assert.Throws<CryptographicException>(() => service.Validate(signed)); device.NonExportable = true;
        device.Machine = "another-machine"; Assert.Throws<CryptographicException>(() => service.Validate(signed)); device.Machine = "fixture-machine-id";
        using var otherDevice = new ApprovalTestIdentity(); Assert.Throws<CryptographicException>(() => fixture.Service(otherDevice,directory.Path).Validate(signed));
        using var otherIssuer = RSA.Create(3072); Assert.Throws<InvalidDataException>(() => service.Validate(ApprovalFixture.Sign(fixture.Payload(device),otherIssuer)));
        var wrongProvider = fixture.Payload(device); wrongProvider["provider"] = "unrecognized"; Assert.Throws<InvalidDataException>(() => service.Validate(fixture.Sign(wrongProvider)));
    }

    [Fact]
    public void TamperDuplicateFieldsAndUnexpectedSignedDataAreRejected()
    {
        using var directory = new PlatformTestDirectory(); using var device = new ApprovalTestIdentity(); var service = fixture.Service(device,directory.Path);
        var envelope = JsonNode.Parse(fixture.Sign(fixture.Payload(device)))!.AsObject();
        var payload = JsonNode.Parse(Convert.FromBase64String(envelope["payload"]!.GetValue<string>()))!.AsObject(); payload["licensee"] = "Tampered user";
        envelope["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload.ToJsonString())); Assert.Throws<InvalidDataException>(() => service.Validate(envelope.ToJsonString()));
        var unexpected = fixture.Payload(device); unexpected["override"] = true; Assert.Throws<InvalidDataException>(() => service.Validate(fixture.Sign(unexpected)));
        var valid = JsonNode.Parse(fixture.Sign(fixture.Payload(device)))!.AsObject();
        var duplicateEnvelope = "{\"payload\":" + valid["payload"]!.ToJsonString() + ",\"payload\":" + valid["payload"]!.ToJsonString() + ",\"signature\":" + valid["signature"]!.ToJsonString() + "}";
        Assert.Throws<InvalidDataException>(() => service.Validate(duplicateEnvelope));
        Assert.Throws<InvalidDataException>(() => service.Validate(new string(' ',32769)));
    }

    [Theory]
    [InlineData(-120,-60)]
    [InlineData(360,720)]
    [InlineData(-60,-120)]
    public void ExpiredFutureOrReversedValidityWindowsAreRejected(int issueMinutes,int expiryMinutes)
    {
        using var directory = new PlatformTestDirectory(); using var device = new ApprovalTestIdentity(); var service = fixture.Service(device,directory.Path);
        var payload = fixture.Payload(device); payload["issuedAt"] = ApprovalFixture.Date(fixture.Now.AddMinutes(issueMinutes)); payload["expiresAt"] = ApprovalFixture.Date(fixture.Now.AddMinutes(expiryMinutes));
        Assert.Throws<InvalidOperationException>(() => service.Validate(fixture.Sign(payload)));
    }

    [Fact]
    public void ImportValidatesBeforeReplacingAnInstalledApprovalAndStatusFailsClosed()
    {
        using var directory = new PlatformTestDirectory(); using var device = new ApprovalTestIdentity(); var service = fixture.Service(device,directory.Path);
        Assert.False(service.Status().Approved);
        var source = System.IO.Path.Combine(directory.Path,"incoming.nawa-license"); var signed = fixture.Sign(fixture.Payload(device)); File.WriteAllText(source,signed);
        service.Import(source); var installed = System.IO.Path.Combine(directory.Path,"activation.nawa-license"); Assert.Equal(signed,File.ReadAllText(installed));
        Assert.True(service.Status().Approved); Assert.Equal("Fixture user",service.Status().Licensee);
        File.WriteAllText(source,"{\"payload\":\"not base64\",\"signature\":\"also invalid\"}");
        Assert.Throws<FormatException>(() => service.Import(source)); Assert.Equal(signed,File.ReadAllText(installed));
        File.WriteAllText(installed,File.ReadAllText(source)); Assert.False(service.Status().Approved);
        File.WriteAllText(installed,"{}"); Assert.False(service.Status().Approved);
        Assert.Empty(Directory.EnumerateFiles(directory.Path,"*.tmp"));
    }
}

public sealed class ApprovalFixture : IDisposable
{
    private readonly RSA issuer = RSA.Create(3072);
    private readonly object signing = new();
    public ApprovalAuthority Authority { get; }
    public DateTimeOffset Now { get; } = new(2026,12,12,12,0,0,TimeSpan.Zero);
    public ApprovalFixture()
    {
        var parameters = issuer.ExportParameters(false); var modulus = Convert.ToBase64String(parameters.Modulus!); var exponent = Convert.ToBase64String(parameters.Exponent!);
        Authority = new(1,"nawa",modulus,exponent,ApprovalAuthority.Hash(modulus + "." + exponent)[..24]);
    }
    public OfflineApprovalService Service(ApprovalTestIdentity device,string directory) => new(Authority,device,directory,new FixedClock(Now));
    public JsonObject Payload(ApprovalTestIdentity device) => new()
    {
        ["schema"] = 1,["product"] = "nawa",["authorityId"] = Authority.AuthorityId,["licensee"] = "Fixture user",["licenseId"] = Guid.NewGuid().ToString("D"),
        ["issuedAt"] = Date(Now.AddHours(-1)),["expiresAt"] = Date(Now.AddDays(1)),["machineId"] = device.MachineId(),["provider"] = "tpm",["deviceId"] = device.DeviceId
    };
    public string Sign(JsonObject payload) { lock (signing) return Sign(payload,issuer); }
    public static string Sign(JsonObject payload,RSA issuer)
    {
        var bytes = Encoding.UTF8.GetBytes(payload.ToJsonString()); return new JsonObject { ["payload"] = Convert.ToBase64String(bytes),["signature"] = Convert.ToBase64String(issuer.SignData(bytes,HashAlgorithmName.SHA256,RSASignaturePadding.Pss)) }.ToJsonString();
    }
    public static string Date(DateTimeOffset value) => value.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture);
    public void Dispose() => issuer.Dispose();
    private sealed class FixedClock(DateTimeOffset value) : TimeProvider { public override DateTimeOffset GetUtcNow() => value; }
}

public sealed class ApprovalTestIdentity : IDeviceIdentity,IDisposable
{
    private readonly RSA key = RSA.Create(2048);
    public bool NonExportable { get; set; } = true;
    public bool PrivateKeyAvailable { get; set; } = true;
    public bool TpmUnavailable { get; set; }
    public string Machine { get; set; } = "fixture-machine-id";
    public string MachineId() => Machine;
    public string DeviceId { get { var parameters = key.ExportParameters(false); return ApprovalAuthority.Hash(Convert.ToBase64String(parameters.Modulus!) + "." + Convert.ToBase64String(parameters.Exponent!)); } }
    public IDeviceKey OpenKey(string authorityId,string provider,bool create)
    {
        if (provider == "tpm" && TpmUnavailable) throw new CryptographicException("Fixture TPM unavailable.");
        var copy = RSA.Create(); copy.ImportParameters(key.ExportParameters(PrivateKeyAvailable)); return new TestDeviceKey(copy,NonExportable);
    }
    public void Dispose() => key.Dispose();
    private sealed class TestDeviceKey(RSA rsa,bool nonExportable) : IDeviceKey { public RSA Rsa => rsa; public bool IsNonExportable => nonExportable; public void Dispose() => rsa.Dispose(); }
}

internal sealed class PlatformTestDirectory : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(),"nawa-native-platform-tests-" + Guid.NewGuid().ToString("N"));
    public PlatformTestDirectory() => Directory.CreateDirectory(Path);
    public void Dispose() => Directory.Delete(Path,true);
}
