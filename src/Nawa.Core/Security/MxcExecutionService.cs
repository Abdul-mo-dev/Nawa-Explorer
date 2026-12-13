using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Mxc.Sdk.V1;

namespace Nawa.Core.Security;

/// <summary>Runs executable agent workloads through the real MXC native boundary.</summary>
public sealed class MxcExecutionService
{
    public const string PackageVersion = "1.2.0";
    public static string BackendName => OperatingSystem.IsWindows() ? "ProcessContainer" : OperatingSystem.IsLinux() ? "Bubblewrap" : OperatingSystem.IsMacOS() ? "Seatbelt" : "unsupported";

    public static JsonObject Status(AgentSecurityPolicy policy)
    {
        var value = policy.Json(); value["sdkVersion"] = PackageVersion; value["backend"] = BackendName;
        value["effective"] = policy.Enabled ? "pending-probe" : "disabled";
        value["probeIsExecution"] = false; value["failClosed"] = true;
        try
        {
            var support = MxcPlatform.GetPlatformSupport();
            var backend = ExpectedBackend();
            var available = MxcPlatform.GetAvailableBackends().FirstOrDefault(x => x.Backend == backend);
            value["nativeVersion"] = MxcPlatform.NativeVersion;
            value["supported"] = support.IsSupported && support.AvailableMethods.Contains(backend) && available is not null;
            value["tier"] = available?.Tier?.ToString();
            value["warnings"] = new JsonArray((available?.Warnings ?? []).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
            value["reason"] = support.Reason;
            if (!value["supported"]!.GetValue<bool>() && policy.Enabled) value["effective"] = "blocked";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            value["supported"] = false; value["reason"] = "MXC native runtime is unavailable: " + error.Message;
            if (policy.Enabled) value["effective"] = "blocked";
        }
        return value;
    }

    private static ContainmentBackend ExpectedBackend() => OperatingSystem.IsWindows() ? ContainmentBackend.ProcessContainer :
        OperatingSystem.IsLinux() ? ContainmentBackend.Bubblewrap : OperatingSystem.IsMacOS() ? ContainmentBackend.Seatbelt : ContainmentBackend.Unknown;

    public static void EnsureAvailable(AgentSecurityPolicy policy)
    {
        if (!policy.Enabled) return;
        var status = Status(policy);
        if (status["supported"]?.GetValue<bool>() != true)
            throw new InvalidOperationException("MXC protection is enabled but this host cannot enforce it. " + status["reason"]?.GetValue<string>() + " No unprotected process was started.");
    }

    public async Task EnsureEffectiveAsync(AgentSecurityScope scope, CancellationToken ct)
    {
        if (!scope.Policy.Enabled) return;
        var result = await ProbeAsync(scope, ct, forceNoNetwork: false);
        if (result["effective"]?.GetValue<string>() != "verified-launch")
            throw new InvalidOperationException("MXC protection is enabled, but its native preflight failed on this host. " +
                (result["reason"]?.GetValue<string>() ?? result["stderr"]?.GetValue<string>()) + " No unprotected task was started.");
    }

    public async Task<JsonObject> ProbeAsync(AgentSecurityScope scope, CancellationToken ct, bool forceNoNetwork = true)
    {
        var protectedScope = new AgentSecurityScope(scope.Policy with { Enabled = true, NetworkAccess = forceNoNetwork ? "none" : scope.Policy.NetworkAccess }, scope.DataDirectory, scope.ApplicationDirectory);
        var working = Path.Combine(Path.GetTempPath(), "Nawa-Mxc-Probe-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(working);
        try
        {
            using var process = await SpawnAsync(protectedScope, ShellExecutable(), ShellArguments("echo NAWA_MXC_PROBE_OK"), working, 15, null, ct, allowWorkingDirectoryRead: true);
            process.Input.Dispose();
            var output = DrainAsync(process.Output, 4096); var errors = DrainAsync(process.Error, 4096);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(20));
            int exit;
            try { exit = await process.WaitAsync(deadline.Token); }
            catch { process.Kill(); throw; }
            var stdout = await output.WaitAsync(TimeSpan.FromSeconds(5), ct); var stderr = await errors.WaitAsync(TimeSpan.FromSeconds(5), ct);
            return new JsonObject { ["supported"] = true, ["effective"] = exit == 0 && stdout.Contains("NAWA_MXC_PROBE_OK", StringComparison.Ordinal) ? "verified-launch" : "blocked", ["probeIsExecution"] = true,
                ["backend"] = BackendName, ["exitCode"] = exit, ["stdout"] = stdout, ["stderr"] = stderr,
                ["networkAccess"] = protectedScope.Policy.NetworkAccess, ["scope"] = "This probe verifies one contained command launch under the reported policy. It is not a full filesystem/network escape test." };
        }
        catch (Exception error) when (error is not OperationCanceledException)
        { return new JsonObject { ["supported"] = false, ["effective"] = "blocked", ["backend"] = BackendName, ["probeIsExecution"] = true, ["reason"] = error.Message, ["failClosed"] = true }; }
        finally { try { Directory.Delete(working, true); } catch (IOException) { } }
    }

    public async Task<JsonObject> RunCommandAsync(AgentSecurityScope scope, string command, string workingDirectory, int timeoutSeconds, string[] outputPaths, CancellationToken ct)
    {
        scope.RequirePath(workingDirectory);
        foreach (var output in outputPaths) scope.RequirePath(output, write: true);
        var timeout = Math.Min(Math.Clamp(timeoutSeconds, 1, 600), scope.Policy.MaxCommandSeconds);
        using var process = await SpawnAsync(scope, ShellExecutable(), ShellArguments(command), workingDirectory, timeout, null, ct);
        process.Input.Dispose();
        var outputTask = DrainAsync(process.Output, scope.Policy.MaxOutputKiB * 1024); var errorTask = DrainAsync(process.Error, scope.Policy.MaxOutputKiB * 1024);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(timeout));
        var status = "completed"; int? exit = null;
        try { exit = await process.WaitAsync(deadline.Token); if (process.TimedOut) status = "timed-out"; }
        catch (OperationCanceledException)
        {
            status = ct.IsCancellationRequested ? "cancelled" : "timed-out";
            process.Kill();
            try { exit = await process.WaitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); } catch (TimeoutException) { }
        }
        var stdout = await outputTask.WaitAsync(TimeSpan.FromSeconds(10)); var stderr = await errorTask.WaitAsync(TimeSpan.FromSeconds(10));
        return new JsonObject { ["status"] = status, ["exitCode"] = exit, ["stdout"] = stdout, ["stderr"] = stderr,
            ["workingDirectory"] = workingDirectory, ["outputPaths"] = new JsonArray(outputPaths.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
            ["containment"] = scope.Policy.Enabled ? BackendName : "disabled", ["policyId"] = scope.ScopeKey,
            ["untrustedContent"] = true, ["note"] = status == "completed" ? null : "The process tree was stopped. Changes completed before cancellation may remain." };
    }

    internal async Task<AgentProcess> SpawnAsync(AgentSecurityScope scope, string executable, IEnumerable<string> arguments, string workingDirectory, int timeoutSeconds,
        IReadOnlyDictionary<string, string>? configuredEnvironment, CancellationToken ct, bool allowWorkingDirectoryRead = false)
    {
        ct.ThrowIfCancellationRequested();
        var args = arguments.ToArray();
        if (!scope.Policy.Enabled)
        {
            var start = new ProcessStartInfo(executable) { WorkingDirectory = workingDirectory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var key in start.Environment.Keys.Where(IsSecretEnvironmentName).ToArray()) start.Environment.Remove(key);
            foreach (var item in configuredEnvironment ?? new Dictionary<string, string>()) start.Environment[item.Key] = item.Value;
            foreach (var argument in args) start.ArgumentList.Add(argument);
            var process = new Process { StartInfo = start };
            try { if (!process.Start()) throw new InvalidOperationException("The configured program did not start."); return new AgentProcess(process); }
            catch { process.Dispose(); throw; }
        }
        EnsureAvailable(scope.Policy);
        var temp = Path.Combine(Path.GetTempPath(), "Nawa-Mxc-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
        try
        {
            if (workingDirectory.Length == 0) { workingDirectory = temp; allowWorkingDirectoryRead = true; }
            if (!allowWorkingDirectoryRead) scope.RequirePath(workingDirectory);
            var request = BuildRequest(scope, executable, args, workingDirectory, temp, timeoutSeconds, configuredEnvironment, allowWorkingDirectoryRead);
            if (OperatingSystem.IsWindows())
            {
                var probe = MxcContainer.Probe(request);
                if (probe.Error is not null || probe.Tier is null) throw new InvalidOperationException("MXC rejected this process policy: " + (probe.Error ?? "No compatible isolation tier."));
            }
            var contained = await MxcContainer.SpawnAsync(request, cancellationToken: ct);
            // Native policy errors propagate. No less restrictive retry or alternate backend is attempted.
            return new AgentProcess(contained, temp, TimeSpan.FromMilliseconds(request.TimeoutMs!.Value));
        }
        catch (Exception error)
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
            if (error is OperationCanceledException) throw;
            throw new InvalidOperationException("MXC could not launch the protected workload. No unprotected fallback was used. " + error.Message, error);
        }
    }

    public static ContainerRequest BuildRequest(AgentSecurityScope scope, string executable, string[] arguments, string workingDirectory, string temporaryDirectory,
        int timeoutSeconds, IReadOnlyDictionary<string, string>? configuredEnvironment = null, bool allowWorkingDirectoryRead = false)
    {
        if (!scope.Policy.Enabled) throw new InvalidOperationException("A protected request requires enabled MXC.");
        var read = scope.ReadRoots.Concat(SystemRuntimeReadPaths()).Append(Path.GetFullPath(executable));
        if (allowWorkingDirectoryRead) read = read.Append(Path.GetFullPath(workingDirectory));
        var write = scope.WriteRoots.Append(Path.GetFullPath(temporaryDirectory));
        var request = new ContainerRequest(JoinCommand(executable, arguments))
        {
            WorkingDirectory = workingDirectory, Containment = OperatingSystem.IsWindows() ? new Containment.ProcessContainer() :
                OperatingSystem.IsLinux() ? new Containment.Bubblewrap() : OperatingSystem.IsMacOS() ? new Containment.Seatbelt() : throw new PlatformNotSupportedException("This OS has no supported MXC process backend."),
            Filesystem = new FilesystemPolicy { ReadonlyPaths = read.Where(Path.Exists).Distinct().ToList(), ReadwritePaths = write.Distinct().ToList(), DeniedPaths = scope.DeniedRoots.ToList(), ClearPolicyOnExit = true },
            Network = new NetworkPolicy
            {
                Egress = new NetworkEgressPolicy { Default = scope.Policy.NetworkAccess == "allowed" ? NetworkAction.Allow : NetworkAction.Deny },
                Ingress = new NetworkIngressPolicy { Default = NetworkAction.Deny, HostLoopback = scope.Policy.NetworkAccess == "allowed" ? NetworkAction.Allow : NetworkAction.Deny }
            },
            Ui = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? new UiPolicy { Disable = true, Clipboard = ClipboardPolicy.None, AllowInputInjection = false } : null,
            TimeoutMs = checked((uint)(Math.Min(Math.Clamp(timeoutSeconds, 1, 600), scope.Policy.MaxCommandSeconds) * 1000)),
            Environment = MinimalEnvironment(temporaryDirectory, configuredEnvironment), InheritDefaultEnvironment = false
        };
        return request;
    }

    public static Dictionary<string, string> MinimalEnvironment(string temporaryDirectory, IReadOnlyDictionary<string, string>? configured = null)
    {
        var env = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var key in new[] { "PATH", "LANG", "LC_ALL", "PATHEXT", "SystemRoot", "WINDIR" })
            if (Environment.GetEnvironmentVariable(key) is { Length: > 0 } value) env[key] = value;
        env["TEMP"] = temporaryDirectory; env["TMP"] = temporaryDirectory; env["TMPDIR"] = temporaryDirectory;
        env["LOCALAPPDATA"] = temporaryDirectory; env["APPDATA"] = temporaryDirectory; env["HOME"] = temporaryDirectory; env["USERPROFILE"] = temporaryDirectory;
        if (OperatingSystem.IsWindows()) env["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var (key, value) in configured ?? new Dictionary<string, string>())
        {
            if (string.IsNullOrWhiteSpace(key) || key.Contains('=') || key.Contains('\0') || value.Contains('\0')) throw new ArgumentException("Invalid configured process environment.");
            if (new[] { "HOME", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "TEMP", "TMP", "TMPDIR", "SYSTEMROOT", "WINDIR" }.Contains(key.ToUpperInvariant()))
                throw new ArgumentException("Protected profile and temporary-directory environment variables cannot be overridden.");
            env[key] = value;
        }
        return env;
    }

    private static bool IsSecretEnvironmentName(string key) => key.Contains("TOKEN", StringComparison.OrdinalIgnoreCase) || key.Contains("SECRET", StringComparison.OrdinalIgnoreCase) || key.EndsWith("_KEY", StringComparison.OrdinalIgnoreCase);
    public static string ShellExecutable() => OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe") : "/bin/bash";
    public static string[] ShellArguments(string command) => OperatingSystem.IsWindows()
        ? ["-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command))]
        : ["--noprofile", "--norc", "-c", command];

    public static string JoinCommand(string executable, IEnumerable<string> arguments) => string.Join(' ', new[] { executable }.Concat(arguments).Select(QuoteArgument));
    private static string QuoteArgument(string argument)
    {
        if (!OperatingSystem.IsWindows()) return "'" + argument.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        var result = new StringBuilder("\""); var slashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') result.Append('\\', slashes * 2 + 1).Append(c);
            else result.Append('\\', slashes).Append(c);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    private static IEnumerable<string> SystemRuntimeReadPaths() => OperatingSystem.IsWindows()
        ? [Environment.GetFolderPath(Environment.SpecialFolder.Windows)]
        : OperatingSystem.IsMacOS() ? ["/System", "/usr", "/bin", "/sbin", "/Library/Apple", "/private/etc/ssl", "/private/etc/resolv.conf"]
        : ["/usr", "/bin", "/lib", "/lib64", "/etc/ssl", "/etc/resolv.conf", "/etc/hosts", "/etc/nsswitch.conf", "/etc/ld.so.cache"];

    internal static async Task<string> DrainAsync(TextReader reader, int maximum)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximum);
        const string notice = "\n[Output truncated by the configured resource limit]";
        var text = new StringBuilder(); var buffer = new char[4096]; var truncated = false; var bytes = 0; var highSurrogate = '\0'; int count;
        void Append(Rune rune)
        {
            if (truncated) return;
            if (rune.Utf8SequenceLength > maximum - bytes) { truncated = true; return; }
            Span<char> scalar = stackalloc char[2];
            text.Append(scalar[..rune.EncodeToUtf16(scalar)]); bytes += rune.Utf8SequenceLength;
        }
        while ((count = await reader.ReadAsync(buffer.AsMemory())) != 0)
        {
            // Continue draining after the cap so a child cannot block on a full output pipe.
            if (truncated) continue;
            for (var i = 0; i < count && !truncated; i++)
            {
                var current = buffer[i];
                if (highSurrogate != '\0')
                {
                    var previous = highSurrogate; highSurrogate = '\0';
                    if (char.IsLowSurrogate(current)) { Append(new Rune(previous, current)); continue; }
                    Append(Rune.ReplacementChar);
                }
                if (char.IsHighSurrogate(current)) highSurrogate = current;
                else Append(char.IsLowSurrogate(current) ? Rune.ReplacementChar : new Rune(current));
            }
        }
        if (highSurrogate != '\0') Append(Rune.ReplacementChar);
        var value = text.ToString();
        if (!truncated) return value;
        // The notice is part of the same UTF-8 byte budget. Trim only complete Unicode scalars.
        var suffix = Utf8Prefix(notice, maximum);
        return Utf8Prefix(value, maximum - Encoding.UTF8.GetByteCount(suffix)) + suffix;
    }

    private static string Utf8Prefix(string value, int maximum)
    {
        var bytes = 0; var chars = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (rune.Utf8SequenceLength > maximum - bytes) break;
            bytes += rune.Utf8SequenceLength; chars += rune.Utf16SequenceLength;
        }
        return value[..chars];
    }
}

internal sealed class AgentProcess : IDisposable
{
    private readonly Process? host;
    private readonly MxcProcess? contained;
    private readonly string? temporaryDirectory;
    private readonly Timer? deadline;
    private Exception? deadlineFailure;
    public StreamWriter Input { get; }
    public StreamReader Output { get; }
    public StreamReader Error { get; }
    public bool TimedOut { get; private set; }
    public bool HasExited => host?.HasExited ?? contained!.TryGetExitCode(out _);
    public AgentProcess(Process host) { this.host = host; Input = host.StandardInput; Output = host.StandardOutput; Error = host.StandardError; }
    public AgentProcess(MxcProcess contained, string temporaryDirectory, TimeSpan timeout)
    {
        this.contained = contained; this.temporaryDirectory = temporaryDirectory;
        Input = new StreamWriter(contained.StandardInput ?? throw new IOException("MXC did not provide standard input."), new UTF8Encoding(false)) { AutoFlush = true };
        Output = new StreamReader(contained.StandardOutput ?? throw new IOException("MXC did not provide standard output."), new UTF8Encoding(false));
        Error = new StreamReader(contained.StandardError ?? throw new IOException("MXC did not provide standard error."), new UTF8Encoding(false));
        deadline = new Timer(_ =>
        {
            TimedOut = true;
            try { Kill(); } catch (Exception error) when (error is not OutOfMemoryException) { deadlineFailure = error; }
        }, null, timeout, Timeout.InfiniteTimeSpan);
    }
    public async Task<int> WaitAsync(CancellationToken ct)
    {
        if (host is not null) { await host.WaitForExitAsync(ct); return host.ExitCode; }
        var result = await contained!.WaitAsync(ct); TimedOut |= result.TimedOut;
        if (deadlineFailure is not null) throw new IOException("MXC reported an error stopping the process at its deadline.", deadlineFailure);
        return result.ExitCode;
    }
    public void Kill() { try { if (host is not null) { if (!host.HasExited) host.Kill(true); } else contained!.Kill(); } catch (InvalidOperationException) { } }
    public void Dispose()
    {
        deadline?.Dispose(); Kill(); Input.Dispose(); Output.Dispose(); Error.Dispose(); host?.Dispose(); contained?.Dispose();
        if (temporaryDirectory is not null) try { Directory.Delete(temporaryDirectory, true); } catch (IOException) { }
    }
}
