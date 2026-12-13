using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Nawa.Documents;

namespace Nawa.Ocr.Windows;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.InputEncoding = new UTF8Encoding(false); Console.OutputEncoding = new UTF8Encoding(false);
        using var cancellation = new CancellationTokenSource(); Console.CancelKeyPress += (_, eventArgs) => { eventArgs.Cancel = true; cancellation.Cancel(); };
        string? reportPath = null; OcrProtocol.Response response;
        try
        {
            if (args.Length == 3 && args[0] == "--acceptance" && args[1] == "--report")
            {
                reportPath = ValidateReportPath(args[2]); args = ["--acceptance"];
            }
            if (args.Length != 1 || args[0] is not ("--stdio" or "--status" or "--acceptance")) throw new ArgumentException("Use --stdio, --status, or --acceptance [--report <absolute-new-json-path>].");
            OcrProtocol.Request request;
            if (args[0] == "--stdio")
            {
                using var inputDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token); inputDeadline.CancelAfter(TimeSpan.FromSeconds(15));
                var input = await OcrProtocol.ReadBoundedAsync(Console.In, OcrProtocol.MaximumRequestCharacters, inputDeadline.Token).ConfigureAwait(false);
                request = JsonSerializer.Deserialize<OcrProtocol.Request>(input, OcrProtocol.Json) ?? throw new ArgumentException("The OCR request was empty.");
                if (request.Protocol != OcrProtocol.Version) throw new ArgumentException("Unsupported OCR protocol version.");
                if (request.Operation is not ("status" or "recognize")) throw new ArgumentException("Only status and recognize are accepted over the OCR protocol.");
            }
            else request = new(OcrProtocol.Version, args[0] == "--status" ? "status" : "acceptance");
            var readiness = WindowsOcrEngine.Readiness();
            switch (request.Operation)
            {
                case "status":
                    if (request.ImageBase64 is not null || request.Language is not null) throw new ArgumentException("Status does not accept image or language arguments.");
                    response = new(OcrProtocol.Version, "ok", Readiness: readiness); break;
                case "recognize":
                    if (!readiness.Available) throw new OcrFailure(readiness.Code, readiness.Message);
                    if (request.ImageBase64 is null || request.ImageBase64.Length > (OcrProtocol.MaximumImageBytes + 2L) / 3 * 4) throw new ArgumentException("Supply a bounded base64-encoded image.");
                    var bytes = Convert.FromBase64String(request.ImageBase64);
                    response = new(OcrProtocol.Version, "ok", Readiness: readiness, Result: await WindowsOcrEngine.RecognizeAsync(bytes, request.Language, readiness, cancellation.Token).ConfigureAwait(false)); break;
                default:
                    var acceptance = await WindowsOcrAcceptance.RunAsync(readiness, cancellation.Token).ConfigureAwait(false);
                    var passed = acceptance.GetProperty("status").GetString() == "passed";
                    response = new(OcrProtocol.Version, passed ? "ok" : "error", passed ? null : "OCR_ACCEPTANCE_FAILED", passed ? null : "One or more actual Windows OCR acceptance requirements were not met; read the report checks.", Readiness: readiness, Acceptance: acceptance); break;
            }
        }
        catch (Exception error)
        {
            response = new(OcrProtocol.Version, "error", error switch { OcrFailure failure => failure.Code, OperationCanceledException => "OCR_CANCELLED", ArgumentException or FormatException or JsonException => "OCR_INVALID_REQUEST", UnauthorizedAccessException => "OCR_PERMISSION_DENIED", _ => "OCR_WINDOWS_FAILED" }, error.Message);
        }
        var json = JsonSerializer.Serialize(response, OcrProtocol.Json);
        if (reportPath is not null)
        {
            try { await WritePrivateNewReportAsync(reportPath, json, cancellation.Token).ConfigureAwait(false); }
            catch (Exception error)
            {
                response = response with { Status = "error", Code = "OCR_REPORT_FAILED", Message = "The acceptance report could not be created without overwriting an existing file: " + error.Message }; json = JsonSerializer.Serialize(response, OcrProtocol.Json);
            }
        }
        await Console.Out.WriteLineAsync(json).ConfigureAwait(false); return response.Status == "ok" ? 0 : 1;
    }

    private static string ValidateReportPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetExtension(path) != ".json") throw new ArgumentException("The acceptance report must be a new absolute .json path.");
        path = Path.GetFullPath(path); var parent = Path.GetDirectoryName(path) ?? throw new ArgumentException("The acceptance report needs a parent directory.");
        if (!Directory.Exists(parent) || File.Exists(path) || Directory.Exists(path)) throw new IOException("The report directory must already exist and its destination file must not exist.");
        // Do not write through reparse points supplied to the hidden package application.
        for (var directory = new DirectoryInfo(parent); directory is not null; directory = directory.Parent)
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("The report path must not traverse a reparse point.");
        return path;
    }

    private static async Task WritePrivateNewReportAsync(string path, string json, CancellationToken cancellationToken)
    {
        var currentUser = WindowsIdentity.GetCurrent().User ?? throw new UnauthorizedAccessException("Could not identify the current Windows user.");
        var security = new FileSecurity(); security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false); security.SetOwner(currentUser);
        security.AddAccessRule(new FileSystemAccessRule(currentUser, FileSystemRights.FullControl, AccessControlType.Allow));
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, ".nawa-ocr-report-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var file = FileSystemAclExtensions.Create(new FileInfo(temporary), FileMode.CreateNew, FileSystemRights.Write | FileSystemRights.ReadPermissions, FileShare.None, 8192, FileOptions.Asynchronous | FileOptions.WriteThrough, security))
            {
                var bytes = Encoding.UTF8.GetBytes(json + "\n"); await file.WriteAsync(bytes, cancellationToken).ConfigureAwait(false); await file.FlushAsync(cancellationToken).ConfigureAwait(false); file.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested(); File.Move(temporary, path, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
