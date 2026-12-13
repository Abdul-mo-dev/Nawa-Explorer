using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Nawa.Platform.Tests;

public sealed class ProtectedSecretStoreTests
{
    private const string Password = "Nawa fixture password: 日本語 العربية";

    [Fact]
    public async Task SecretsPersistEncryptedAndCanBeRemovedAfterReopening()
    {
        using var directory = new PlatformTestDirectory(); const string value = "api-key-secret-日本語-العربية";
        using (var vault = await ProtectedSecretStore.OpenAsync(directory.Path,Password))
        {
            await vault.SetAsync("model:fixture",value); Assert.Equal(value,await vault.GetAsync("model:fixture")); Assert.Null(await vault.GetAsync("missing"));
            await Task.WhenAll(Enumerable.Range(0,12).Select(index => vault.SetAsync("parallel:" + index,"value-" + index)));
            foreach (var index in Enumerable.Range(0,12)) Assert.Equal("value-" + index,await vault.GetAsync("parallel:" + index));
        }
        var encoded = await File.ReadAllTextAsync(System.IO.Path.Combine(directory.Path,"credentials.enc.json"));
        Assert.DoesNotContain("api-key-secret",encoded); Assert.DoesNotContain(Password,encoded);
        using var reopened = await ProtectedSecretStore.OpenAsync(directory.Path,Password); Assert.Equal(value,await reopened.GetAsync("model:fixture"));
        await reopened.RemoveAsync("model:fixture"); Assert.Null(await reopened.GetAsync("model:fixture"));
    }

    [PortableVaultFact]
    public async Task WrongPasswordAndDamagedHeaderCannotUnlockOrModifyTheVault()
    {
        using var directory = new PlatformTestDirectory(); using (var vault = await ProtectedSecretStore.OpenAsync(directory.Path,Password)) await vault.SetAsync("oauth:fixture","refresh-secret");
        var headerPath = System.IO.Path.Combine(directory.Path,"vault.json"); var credentialPath = System.IO.Path.Combine(directory.Path,"credentials.enc.json");
        var header = await File.ReadAllTextAsync(headerPath); var credentials = await File.ReadAllTextAsync(credentialPath);
        await Assert.ThrowsAnyAsync<CryptographicException>(() => ProtectedSecretStore.OpenAsync(directory.Path,"This is the wrong password"));
        Assert.Equal(header,await File.ReadAllTextAsync(headerPath)); Assert.Equal(credentials,await File.ReadAllTextAsync(credentialPath));
        var damaged = JsonNode.Parse(header)!.AsObject(); var tag = Convert.FromBase64String(damaged["check"]!["tag"]!.GetValue<string>()); tag[0] ^= 1; damaged["check"]!["tag"] = Convert.ToBase64String(tag);
        await File.WriteAllTextAsync(headerPath,damaged.ToJsonString()); await Assert.ThrowsAnyAsync<CryptographicException>(() => ProtectedSecretStore.OpenAsync(directory.Path,Password));
        Assert.Equal(credentials,await File.ReadAllTextAsync(credentialPath));
    }

    [Fact]
    public async Task SwappingEncryptedCredentialNamesFailsAuthentication()
    {
        using var directory = new PlatformTestDirectory(); using var vault = await ProtectedSecretStore.OpenAsync(directory.Path,Password);
        await vault.SetAsync("model:one","first key"); await vault.SetAsync("model:two","second key");
        var path = System.IO.Path.Combine(directory.Path,"credentials.enc.json"); var values = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        var first = values["model:one"]!.DeepClone(); var second = values["model:two"]!.DeepClone(); values["model:one"] = second; values["model:two"] = first;
        await File.WriteAllTextAsync(path,values.ToJsonString());
        await Assert.ThrowsAnyAsync<CryptographicException>(() => vault.GetAsync("model:one")); await Assert.ThrowsAnyAsync<CryptographicException>(() => vault.GetAsync("model:two"));
    }

    [Fact]
    public async Task CiphertextTamperingAndMalformedCredentialRecordsAreSurfaced()
    {
        using var directory = new PlatformTestDirectory(); using var vault = await ProtectedSecretStore.OpenAsync(directory.Path,Password);
        await vault.SetAsync("model:one","sensitive value"); var path = System.IO.Path.Combine(directory.Path,"credentials.enc.json");
        var original = await File.ReadAllTextAsync(path); var values = JsonNode.Parse(original)!.AsObject(); var field = OperatingSystem.IsWindows() ? "data" : "ciphertext";
        var bytes = Convert.FromBase64String(values["model:one"]![field]!.GetValue<string>()); bytes[bytes.Length / 2] ^= 1; values["model:one"]![field] = Convert.ToBase64String(bytes);
        await File.WriteAllTextAsync(path,values.ToJsonString()); await Assert.ThrowsAnyAsync<CryptographicException>(() => vault.GetAsync("model:one"));
        values["model:one"] = "corrupt record"; await File.WriteAllTextAsync(path,values.ToJsonString()); await Assert.ThrowsAsync<InvalidDataException>(() => vault.GetAsync("model:one"));
        values = JsonNode.Parse(original)!.AsObject(); values["model:one"]![field] = "invalid base64!"; await File.WriteAllTextAsync(path,values.ToJsonString());
        await Assert.ThrowsAnyAsync<CryptographicException>(() => vault.GetAsync("model:one"));
    }

    [PortableVaultFact]
    public async Task MissingHeaderDoesNotReplaceTheKeyOfExistingEncryptedCredentials()
    {
        using var directory = new PlatformTestDirectory(); using (var vault = await ProtectedSecretStore.OpenAsync(directory.Path,Password)) await vault.SetAsync("model:one","recoverable with original header");
        var path = System.IO.Path.Combine(directory.Path,"credentials.enc.json"); var before = await File.ReadAllTextAsync(path);
        File.Delete(System.IO.Path.Combine(directory.Path,"vault.json"));
        await Assert.ThrowsAsync<InvalidDataException>(() => ProtectedSecretStore.OpenAsync(directory.Path,Password));
        Assert.Equal(before,await File.ReadAllTextAsync(path)); Assert.False(ProtectedSecretStore.HasVault(directory.Path));
    }

    [Fact]
    public async Task DisposalIsIdempotentAndPreventsFurtherCredentialOperations()
    {
        using var directory = new PlatformTestDirectory(); var vault = await ProtectedSecretStore.OpenAsync(directory.Path,Password); vault.Dispose(); vault.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => vault.GetAsync("model:one"));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => vault.SetAsync("model:one","later"));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => vault.RemoveAsync("model:one"));
    }
}

internal sealed class PortableVaultFactAttribute : FactAttribute
{
    public PortableVaultFactAttribute() { if (OperatingSystem.IsWindows()) Skip = "Password-derived vault behavior applies to non-Windows platforms; Windows uses DPAPI."; }
}
