using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nawa.Distribution;

public static class WindowsAcceptance
{
    public static async Task RunOcrAsync(string packageFamily, string report, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Packaged OCR acceptance runs on Windows.");
        if (!Regex.IsMatch(packageFamily, @"^[A-Za-z0-9.-]+_[a-z0-9]{13}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))) throw new ArgumentException("Supply the installed Nawa package family name from Get-AppxPackage.");
        report = Path.GetFullPath(report);
        if (File.Exists(report) || Directory.Exists(report)) throw new IOException("Choose a new report path.");
        Directory.CreateDirectory(Path.GetDirectoryName(report)!);
        if (report.Contains('"')) throw new ArgumentException("The report path cannot contain quotes.");
        var processId = Activate(packageFamily + "!NawaOcr", "--acceptance --report \"" + report + "\"");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(90));
        while (!File.Exists(report)) await Task.Delay(250, timeout.Token);
        // The helper atomically publishes its report after recognition, not while it is being written.
        using var data = JsonDocument.Parse(await File.ReadAllTextAsync(report, timeout.Token));
        Console.WriteLine(JsonSerializer.Serialize(new { status = "report-created", processId, report, acceptance = data.RootElement }));
        ValidateReport(data.RootElement, packageFamily);
    }

    public static void ValidateReport(JsonElement response, string packageFamily)
    {
        if (!response.TryGetProperty("protocol", out var version) || version.GetInt32() != 1 ||
            !response.TryGetProperty("acceptance", out var acceptance) || acceptance.ValueKind != JsonValueKind.Object ||
            !acceptance.TryGetProperty("schema", out var schema) || schema.GetString() != "nawa.windows-ocr.acceptance.v1")
            throw new InvalidDataException("The OCR helper did not return a supported acceptance report.");
        var identity = acceptance.TryGetProperty("packageIdentity", out var package) ? package.GetString() : null;
        var parts = identity?.Split('_');
        // Package full name: name_version_architecture_resourceId_publisherId.
        if (parts is not { Length: 5 } || parts[0] + "_" + parts[4] != packageFamily)
            throw new InvalidDataException("The OCR report was not produced by the requested installed Nawa package.");
        if (!response.TryGetProperty("status", out var status) || status.GetString() != "ok" ||
            !acceptance.TryGetProperty("status", out var outcome) || outcome.GetString() != "passed")
            throw new InvalidOperationException("Windows OCR acceptance did not pass. Read the saved report for the actual readiness and recognition results.");
        if (!acceptance.TryGetProperty("checks", out var checks) || checks.ValueKind != JsonValueKind.Array ||
            !checks.EnumerateArray().Any(check => check.TryGetProperty("id", out var id) && id.GetString() == "recognize-en-US" && check.TryGetProperty("status", out var state) && state.GetString() == "passed"))
            throw new InvalidDataException("The OCR report contains no successful required English recognition check.");
    }

    [SupportedOSPlatform("windows")]
    private static uint Activate(string appId, string arguments)
    {
        var manager = (IApplicationActivationManager)new ApplicationActivationManager();
        try
        {
            var result = manager.ActivateApplication(appId, arguments, 2, out var processId);
            Marshal.ThrowExceptionForHR(result); return processId;
        }
        finally { Marshal.FinalReleaseComObject(manager); }
    }

    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    private class ApplicationActivationManager { }

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string applicationUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options, out uint processId);
    }
}
