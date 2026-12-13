using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Nawa.Documents;

/// <summary>Microsoft's documented per-process package identity check; no registry or reflection inference.</summary>
public static class WindowsPackageIdentity
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, StringBuilder? packageFullName);

    [SupportedOSPlatform("windows")]
    public static string? Current()
    {
        var length = 0; var result = GetCurrentPackageFullName(ref length, null);
        if (result == 15700) return null; // APPMODEL_ERROR_NO_PACKAGE, distinct from an API failure.
        if (result != 122 || length is < 1 or > 32768) throw new Win32Exception(result, "Windows could not determine this process's package identity.");
        var value = new StringBuilder(length); result = GetCurrentPackageFullName(ref length, value);
        if (result != 0) throw new Win32Exception(result, "Windows could not read this process's package identity.");
        return value.ToString();
    }
}
