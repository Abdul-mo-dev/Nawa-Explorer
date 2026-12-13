using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nawa.Licensing;

public sealed record ApprovalAuthority(int Schema, string Product, string Modulus, string Exponent, string AuthorityId)
{
    public static ApprovalAuthority LoadEmbedded()
    {
        using var input = Assembly.GetExecutingAssembly().GetManifestResourceStream("Nawa.ApprovalAuthority")
            ?? throw new InvalidDataException("The application has no embedded approval authority.");
        var value = JsonSerializer.Deserialize<ApprovalAuthority>(input, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("The approval authority is invalid.");
        value.Validate();
        return value;
    }

    public void Validate()
    {
        if (Schema != 1 || Product != "nawa" || Convert.FromBase64String(Modulus).Length != 384 || Exponent != "AQAB"
            || AuthorityId != Hash(Modulus + "." + Exponent)[..24])
            throw new InvalidDataException("The embedded Nawa approval authority is invalid.");
    }

    public RSA CreatePublicKey()
    {
        Validate();
        var rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters { Modulus = Convert.FromBase64String(Modulus), Exponent = Convert.FromBase64String(Exponent) });
        return rsa;
    }

    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}

public interface IDeviceKey : IDisposable
{
    RSA Rsa { get; }
    bool IsNonExportable { get; }
}

public interface IDeviceIdentity
{
    string MachineId();
    IDeviceKey OpenKey(string authorityId, string provider, bool create);
}

public sealed record ApprovalStatus(bool Approved, string Message, string? Licensee = null, string? LicenseId = null, DateTimeOffset? ExpiresAt = null);
