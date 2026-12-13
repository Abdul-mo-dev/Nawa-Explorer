using System.Text.Json.Nodes;
using Nawa.Core;
using Nawa.Core.Contracts;
using Nawa.Documents;
using Nawa.Platform;

namespace Nawa.Cli;

internal sealed class CliProfile : IAsyncDisposable
{
    private readonly FileStream profileLock;
    private readonly ProtectedSecretStore secrets;
    private readonly TextWriter diagnostics;
    public NawaApplication Application { get; }
    private CliProfile(FileStream profileLock, ProtectedSecretStore secrets, NawaApplication application, TextWriter diagnostics)
    { this.profileLock = profileLock; this.secrets = secrets; Application = application; this.diagnostics = diagnostics; }

    public static async Task<CliProfile> OpenAsync(string? requested, TextWriter diagnostics, bool interactive, CancellationToken ct)
    {
        var directory = Path.GetFullPath(requested ?? Environment.GetEnvironmentVariable("NAWA_DATA_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NawaStandalone"));
        Directory.CreateDirectory(directory);
        FileStream profileLock;
        try { profileLock = new FileStream(Path.Combine(directory, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new IOException("This Nawa profile is open in another process. Close that instance or select another --profile directory. File-only commands do not need a profile.", error); }
        ProtectedSecretStore? secrets = null;
        try
        {
            var password = Environment.GetEnvironmentVariable("NAWA_VAULT_PASSWORD");
            if (ProtectedSecretStore.NeedsPassphrase && string.IsNullOrEmpty(password))
            {
                if (!interactive) throw new InvalidOperationException("This profile needs its credential-vault password. Supply NAWA_VAULT_PASSWORD to this process, or run an interactive profile command. Do not place the password in command-line arguments.");
                await diagnostics.WriteAsync(ProtectedSecretStore.HasVault(directory) ? "Nawa vault password: " : "Create a Nawa vault password (at least 12 characters): ");
                await diagnostics.FlushAsync();
                var characters = new List<char>();
                while (true)
                {
                    ct.ThrowIfCancellationRequested(); var key = Console.ReadKey(intercept: true);
                    if (key.Key == ConsoleKey.Enter) break;
                    if (key.Key == ConsoleKey.Backspace) { if (characters.Count > 0) characters.RemoveAt(characters.Count - 1); }
                    else if (!char.IsControl(key.KeyChar) && characters.Count < 1024) characters.Add(key.KeyChar);
                }
                password = new string(characters.ToArray()); characters.Clear(); await diagnostics.WriteLineAsync();
            }
            secrets = await ProtectedSecretStore.OpenAsync(directory, password, ct);
            var environment = new NawaEnvironment(directory, AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "Content"));
            var application = await NawaApplication.CreateAsync(environment, new CliNativeHost(), secrets, context => new DocumentModule(context.NativeHost, context.Events, context.Workspace.RecordRecentAsync, Path.Combine(context.Environment.DataDirectory, "recovery")), ct);
            return new CliProfile(profileLock, secrets, application, diagnostics);
        }
        catch { secrets?.Dispose(); profileLock.Dispose(); throw; }
    }
    public async ValueTask DisposeAsync()
    {
        try
        {
            try
            {
                var documents = await Application.InvokeAsync("documents.list") as JsonArray ?? [];
                foreach (var document in documents.OfType<JsonObject>().Where(item => item.Flag("dirty") && item.Flag("canSave")))
                {
                    try
                    {
                        await Application.InvokeAsync("documents.recovery.checkpoint", new JsonObject { ["id"] = document["id"]!.DeepClone(), ["expectedRevision"] = document["revision"]!.DeepClone() });
                        await diagnostics.WriteLineAsync("Unsaved document changes were checkpointed for desktop recovery: " + document.Text("path"));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                    { await diagnostics.WriteLineAsync("The unsaved document recovery checkpoint failed; no save was retried: " + error.Message); }
                }
            }
            finally { await Application.DisposeAsync(); }
        }
        finally { secrets.Dispose(); profileLock.Dispose(); }
    }
    private sealed class CliNativeHost : INativeHost
    {
        public Task<JsonNode?> InvokeAsync(string operation, JsonObject args, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            throw new NotSupportedException("The native CLI has no window or system dialog for '" + operation + "'. Supply an explicit path, or open the desktop application for this operation.");
        }
    }
}
