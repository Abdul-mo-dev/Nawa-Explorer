using System.Text;
using System.Text.Json.Nodes;
using Nawa.Licensing;

namespace Nawa.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) => { eventArgs.Cancel = true; cancellation.Cancel(); };
        try
        {
            EnsureReleaseApproval();
            return await CliRunner.RunAsync(args, Console.In, Console.Out, Console.Error, !Console.IsInputRedirected, cancellation.Token);
        }
        catch (Exception error)
        {
            // stdout is reserved exclusively for MCP protocol messages in server mode.
            await Console.Error.WriteLineAsync(CliErrors.Describe(error).ToJsonString());
            return CliErrors.ExitCode(error);
        }
    }

    private static void EnsureReleaseApproval()
    {
#if !DEBUG
        if (!OperatingSystem.IsWindows()) return;
        var authority = ApprovalAuthority.LoadEmbedded();
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nawa", "Licensing", authority.AuthorityId);
        var approval = new OfflineApprovalService(authority, new WindowsDeviceIdentity(), directory).Status();
        if (!approval.Approved) throw new UnauthorizedAccessException("This PC needs its existing signed Nawa approval. Open Nawa to export a device request and import the signed approval. " + approval.Message);
#endif
    }
}

internal static class CliErrors
{
    public static int ExitCode(Exception error) => error switch { OperationCanceledException => 130, ArgumentException or System.Text.Json.JsonException or NotSupportedException => 1, IOException or UnauthorizedAccessException => 2, _ => 3 };
    public static JsonObject Describe(Exception error) => new()
    {
        ["status"] = "error", ["code"] = ExitCode(error),
        ["error"] = error is Nawa.Documents.DocumentOperationException document ? document.Code.ToLowerInvariant() : error switch { OperationCanceledException => "cancelled", UnauthorizedAccessException => "permission_denied", FileNotFoundException or DirectoryNotFoundException => "file_not_found", IOException => "file_error", ArgumentException or System.Text.Json.JsonException => "invalid_arguments", NotSupportedException => "unsupported_operation", _ => "operation_failed" },
        ["message"] = error.Message
    };
}
