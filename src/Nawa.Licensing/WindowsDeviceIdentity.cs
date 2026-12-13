using System.Globalization;
using System.Management;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace Nawa.Licensing;

[SupportedOSPlatform("windows")]
public sealed class WindowsDeviceIdentity : IDeviceIdentity
{
    public string MachineId()
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        var guid = key?.GetValue("MachineGuid") as string;
        using var query = new ManagementObjectSearcher("SELECT UUID FROM Win32_ComputerSystemProduct");
        query.Options.Timeout = TimeSpan.FromSeconds(5);
        string? uuid = null;
        using var results = query.Get();
        foreach (ManagementObject item in results)
        {
            using (item) uuid = Convert.ToString(item["UUID"], CultureInfo.InvariantCulture);
            break;
        }
        if (string.IsNullOrWhiteSpace(guid) || string.IsNullOrWhiteSpace(uuid)) throw new InvalidOperationException("Windows could not read this PC's identity. Check the WMI service.");
        return ApprovalAuthority.Hash("nawa-machine-v1\n" + guid.Trim().ToLowerInvariant() + "\n" + uuid.Trim().ToLowerInvariant());
    }

    public IDeviceKey OpenKey(string authorityId, string provider, bool create)
    {
        if (provider is not ("tpm" or "software")) throw new CryptographicException("Invalid device key provider.");
        var storage = provider == "tpm" ? new CngProvider("Microsoft Platform Crypto Provider") : CngProvider.MicrosoftSoftwareKeyStorageProvider;
        var name = "Nawa.OfflineLicense." + authorityId + "." + provider + ".v1";
        CngKey key;
        if (CngKey.Exists(name, storage)) key = CngKey.Open(name, storage, CngKeyOpenOptions.Silent);
        else
        {
            if (!create) throw new CryptographicException("The device key is missing. Use the original Windows account or export a new request.");
            var options = new CngKeyCreationParameters { Provider = storage, ExportPolicy = CngExportPolicies.None, KeyUsage = CngKeyUsages.Signing, UIPolicy = new(CngUIProtectionLevels.None) };
            options.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None));
            key = CngKey.Create(CngAlgorithm.Rsa, name, options);
        }
        return new WindowsKey(key);
    }

    private sealed class WindowsKey(CngKey key) : IDeviceKey
    {
        public RSA Rsa { get; } = new RSACng(key);
        public bool IsNonExportable => key.ExportPolicy == CngExportPolicies.None;
        public void Dispose() { Rsa.Dispose(); key.Dispose(); }
    }
}
